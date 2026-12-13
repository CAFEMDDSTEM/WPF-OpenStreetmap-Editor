using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Input;
using WPF_OpenStreetmap_Editor.Models;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Views;

public partial class OsmRevertWindow : Window {
    private static LocalizationService L => LocalizationService.Instance;
    private readonly OsmAccount _account;
    private readonly OsmAccountCredential _credential;
    private readonly OsmRevertService _revertService;
    private readonly Action<string, bool>? _notify;
    private OsmRevertPlan? _plan;
    private bool _isBusy;
    private bool _allowClose;

    public OsmRevertWindow(
        OsmApiClient api,
        OsmAccount account,
        OsmAccountCredential credential,
        Action<string, bool>? notify = null) {
        InitializeComponent();
        Closing += Window_Closing;
        ThemeService.ApplyWindowTheme(this);
        _revertService = new OsmRevertService(api);
        _account = account;
        _credential = credential;
        _notify = notify;
    }

    public long RevertedChangesetId => _plan?.ChangesetId ?? 0;
    public long UploadedChangesetId { get; private set; }
    public string? UploadWarning { get; private set; }

    private async void Review_Click(object sender, RoutedEventArgs e) {
        _plan = null;
        ConfirmCheckBox.IsChecked = false;
        ConfirmCheckBox.IsEnabled = false;
        UploadButton.IsEnabled = false;
        RevertItemsListView.ItemsSource = null;
        PlanSummaryTextBlock.Text = L.GetString("Osm.Revert.NoPreview");
        if (!long.TryParse(ChangesetIdTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var changesetId) || changesetId <= 0) {
            StatusTextBlock.Text = L.GetString("Osm.Revert.InvalidChangesetId");
            return;
        }

        SetBusy(true);
        PlanSummaryTextBlock.Text = L.GetString("Osm.Revert.Loading");
        StatusTextBlock.Text = "";
        try {
            _plan = await _revertService.PrepareAsync(_account.ApiBaseUrl, changesetId);
            RevertItemsListView.ItemsSource = _plan.Items.Select(CreateRow).ToList();
            PlanSummaryTextBlock.Text = L.Format("Osm.Revert.Summary", _plan.ReadyCount, _plan.SkippedCount);
            ConfirmCheckBox.IsEnabled = _plan.ReadyCount > 0;
            StatusTextBlock.Text = _plan.ReadyCount > 0
                ? L.GetString("Osm.Revert.ReviewComplete")
                : L.GetString("Osm.Revert.NothingSafeToUpload");
            UpdateUploadButton();
        } catch (OsmApiException ex) {
            Logger.Error($"Failed to prepare revert for OSM changeset {changesetId}", ex);
            PlanSummaryTextBlock.Text = L.GetString("Osm.Revert.NoPreview");
            StatusTextBlock.Text = L.Format("Osm.Revert.RequestFailed", (int)ex.ResponseStatusCode, ex.ResponseBody.Trim());
        } catch (Exception ex) {
            Logger.Error($"Failed to prepare revert for OSM changeset {changesetId}", ex);
            PlanSummaryTextBlock.Text = L.GetString("Osm.Revert.NoPreview");
            StatusTextBlock.Text = L.Format("Osm.Revert.Error", ex.Message);
        } finally {
            SetBusy(false);
        }
    }

    private async void Upload_Click(object sender, RoutedEventArgs e) {
        if (_plan is null || !ConfirmCheckBox.IsChecked.GetValueOrDefault()) return;

        SetBusy(true);
        try {
            UploadedChangesetId = await _revertService.UploadAsync(
                _account.ApiBaseUrl,
                _credential,
                _plan,
                ReasonTextBox.Text);
            StatusTextBlock.Text = L.Format("Osm.Revert.Uploaded", UploadedChangesetId);
            _allowClose = true;
            DialogResult = true;
        } catch (OsmRevertCloseException ex) {
            Logger.Error($"Revert was uploaded but changeset {ex.ChangesetId} could not be closed", ex);
            UploadedChangesetId = ex.ChangesetId;
            UploadWarning = L.Format("Osm.Revert.UploadedCloseFailed", ex.ChangesetId, ex.InnerException?.Message ?? ex.Message);
            StatusTextBlock.Text = UploadWarning;
            _allowClose = true;
            DialogResult = true;
        } catch (OsmApiException ex) {
            Logger.Error($"Failed to upload revert for OSM changeset {_plan.ChangesetId}", ex);
            var detail = string.IsNullOrWhiteSpace(ex.ResponseBody) ? "" : Environment.NewLine + ex.ResponseBody.Trim();
            StatusTextBlock.Text = L.Format("Osm.Revert.UploadFailed", (int)ex.ResponseStatusCode, detail);
            _notify?.Invoke(StatusTextBlock.Text, true);
            if (ex.ResponseStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) {
                new OsmUploadErrorWindow(L.Format("Osm.Revert.AuthorizationFailed", (int)ex.ResponseStatusCode)) { Owner = this }.ShowDialog();
            }
        } catch (Exception ex) {
            Logger.Error($"Failed to upload revert for OSM changeset {_plan.ChangesetId}", ex);
            StatusTextBlock.Text = L.Format("Osm.Revert.Error", ex.Message);
            _notify?.Invoke(StatusTextBlock.Text, true);
        } finally {
            SetBusy(false);
        }
    }

    private void ConfirmCheckBox_Changed(object sender, RoutedEventArgs e) => UpdateUploadButton();

    private void Cancel_Click(object sender, RoutedEventArgs e) {
        if (!_isBusy) Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e) {
        if (_isBusy && !_allowClose) e.Cancel = true;
    }

    private static RevertRow CreateRow(OsmRevertItem item) {
        var primitiveName = item.Type switch {
            OsmRelationMemberType.Node => L.GetString("Osm.Upload.Primitive.Node"),
            OsmRelationMemberType.Way => L.GetString("Osm.Upload.Primitive.Way"),
            OsmRelationMemberType.Relation => L.GetString("Osm.Upload.Primitive.Relation"),
            _ => item.Type.ToString()
        };
        return new RevertRow(
            $"{primitiveName} {item.Id.ToString(CultureInfo.InvariantCulture)}",
            L.GetString(item.ActionKey),
            L.GetString(item.StatusKey));
    }

    private void UpdateUploadButton() {
        UploadButton.IsEnabled = !_isBusy && _plan?.ReadyCount > 0 && ConfirmCheckBox.IsChecked.GetValueOrDefault();
    }

    private void SetBusy(bool isBusy) {
        _isBusy = isBusy;
        ChangesetIdTextBox.IsEnabled = !isBusy;
        ReasonTextBox.IsEnabled = !isBusy;
        ReviewButton.IsEnabled = !isBusy;
        ConfirmCheckBox.IsEnabled = !isBusy && _plan?.ReadyCount > 0;
        CancelButton.IsEnabled = !isBusy;
        UpdateUploadButton();
        Mouse.OverrideCursor = isBusy ? System.Windows.Input.Cursors.Wait : null;
    }

    private sealed record RevertRow(string ObjectName, string Action, string Status);
}

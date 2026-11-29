using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using WPF_OpenStreetmap_Editor.Models;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Views;

public sealed class RelationMemberRow : INotifyPropertyChanged {
    private string _role;
    private readonly string _typeName;
    private string _description;

    public RelationMemberRow(OsmRelationMemberType type, long id, string role, string description) {
        Type = type;
        Id = id;
        _role = role;
        _typeName = LocalizationService.Instance.GetString(TypeNameKey(type));
        _description = description;
    }

    public OsmRelationMemberType Type { get; }

    public long Id { get; }

    public string Role {
        get => _role;
        set {
            if (_role == value) return;
            _role = value;
            OnPropertyChanged();
        }
    }

    public string TypeName => _typeName;

    public string Description {
        get => _description;
        set {
            if (_description == value) return;
            _description = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static string TypeNameKey(OsmRelationMemberType type) {
        return type switch {
            OsmRelationMemberType.Node => "Osm.Upload.Primitive.Node",
            OsmRelationMemberType.Way => "Osm.Upload.Primitive.Way",
            OsmRelationMemberType.Relation => "Osm.Upload.Primitive.Relation",
            _ => "Osm.Upload.Primitive.Node"
        };
    }
}

public sealed record RelationMemberCandidate(OsmRelationMemberType Type, long Id, string Display);

public partial class RelationEditorWindow : Window {
    private readonly MapDocument _document;
    private readonly IReadOnlyList<MapFeature> _selection;
    private readonly OsmRelation? _relation;
    private readonly Func<OsmRelation, CancellationToken, Task<OsmRelationMemberDownloadResult>>? _downloadMissingMembers;
    private CancellationTokenSource? _downloadCancellation;
    private static LocalizationService L => LocalizationService.Instance;
    private readonly ObservableCollection<RelationMemberRow> _members = [];

    public RelationEditorWindow(
        MapDocument document,
        OsmRelation? relation,
        IEnumerable<OsmRelationMember> initialMembers,
        IReadOnlyList<MapFeature>? selection = null,
        Func<OsmRelation, CancellationToken, Task<OsmRelationMemberDownloadResult>>? downloadMissingMembers = null) {
        InitializeComponent();
        Closed += (_, _) => _downloadCancellation?.Cancel();
        _document = document;
        _selection = selection ?? [];
        _relation = relation;
        _downloadMissingMembers = downloadMissingMembers;
        HeaderTextBlock.Text = relation is null
            ? L.GetString("Osm.Relation.HeaderNew")
            : L.Format("Osm.Relation.HeaderFormat", relation.Id, GetRelationType(relation));
        TypeComboBox.ItemsSource = new[] {
            OsmRelationMemberType.Node,
            OsmRelationMemberType.Way,
            OsmRelationMemberType.Relation
        };
        TypeComboBox.SelectedItem = OsmRelationMemberType.Way;
        MembersDataGrid.ItemsSource = _members;
        foreach (var member in initialMembers) {
            _members.Add(CreateRow(member));
        }
        UpdateMemberCount();
        UpdateIncompleteMembersDisplay();
        RefreshCandidates();
    }

    public IReadOnlyList<OsmRelationMember> Members { get; private set; } = [];

    private void TypeComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) {
        RefreshCandidates();
    }

    private void RefreshCandidates() {
        if (TypeComboBox.SelectedItem is not OsmRelationMemberType type) {
            CandidateListBox.ItemsSource = null;
            return;
        }

        var existing = _members
            .Select(static member => (member.Type, member.Id))
            .ToHashSet();
        var candidates = _document.Features
            .Where(feature =>
                feature.Osm is not null &&
                feature.Osm.PrimitiveType == RelationEditService.ToPrimitiveType(type))
            .OrderBy(static feature => feature.Osm!.Id)
            .Select(feature => new RelationMemberCandidate(
                type,
                feature.Osm!.Id,
                Describe(feature)))
            .Where(candidate => !existing.Contains((candidate.Type, candidate.Id)))
            .ToList();
        CandidateListBox.ItemsSource = candidates;
    }

    private void AddMember_Click(object sender, RoutedEventArgs e) {
        if (CandidateListBox.SelectedItem is not RelationMemberCandidate candidate) {
            MessageBox.Show(
                L.GetString("Osm.Relation.EmptySelection"),
                L.GetString("Osm.Relation.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _members.Add(new RelationMemberRow(candidate.Type, candidate.Id, RoleTextBox.Text.Trim(), candidate.Display));
        UpdateMemberCount();
        RefreshCandidates();
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e) {
        foreach (var feature in _selection) {
            if (feature.Osm is null) continue;
            var type = RelationEditService.ToMemberType(feature.Osm.PrimitiveType);
            if (type is null) continue;
            if (_members.Any(member => member.Type == type && member.Id == feature.Osm.Id)) continue;

            _members.Add(new RelationMemberRow(type.Value, feature.Osm.Id, RoleTextBox.Text.Trim(), Describe(feature)));
        }

        UpdateMemberCount();
        RefreshCandidates();
    }

    private void RemoveMember_Click(object sender, RoutedEventArgs e) {
        if (MembersDataGrid.SelectedItem is not RelationMemberRow row) return;
        _members.Remove(row);
        UpdateMemberCount();
        RefreshCandidates();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) {
        if (MembersDataGrid.SelectedItem is not RelationMemberRow row) return;
        var index = _members.IndexOf(row);
        if (index <= 0) return;
        _members.Move(index, index - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e) {
        if (MembersDataGrid.SelectedItem is not RelationMemberRow row) return;
        var index = _members.IndexOf(row);
        if (index < 0 || index >= _members.Count - 1) return;
        _members.Move(index, index + 1);
    }

    private async void DownloadMissingMembers_Click(object sender, RoutedEventArgs e) {
        if (_relation is null || _downloadMissingMembers is null) return;

        _downloadCancellation?.Dispose();
        _downloadCancellation = new CancellationTokenSource();
        DownloadMissingMembersButton.IsEnabled = false;
        CancelMemberDownloadButton.Visibility = Visibility.Visible;
        DownloadStatusTextBlock.Text = L.GetString("Osm.Relation.DownloadingMembers");
        try {
            var result = await _downloadMissingMembers(_relation, _downloadCancellation.Token);
            foreach (var row in _members) row.Description = DescribeMember(row.Type, row.Id);
            UpdateIncompleteMembersDisplay();
            DownloadStatusTextBlock.Text = L.Format(
                "Osm.Relation.DownloadResult",
                result.DownloadedPrimitiveCount,
                result.StillMissingMembers.Count);
        } catch (OperationCanceledException) {
            DownloadStatusTextBlock.Text = L.GetString("Osm.Relation.DownloadCanceled");
        } catch (Exception ex) {
            Logger.Error($"Failed to download missing members for relation {_relation.Id}", ex);
            DownloadStatusTextBlock.Text = L.Format("Osm.Relation.DownloadFailed", ex.Message);
        } finally {
            CancelMemberDownloadButton.Visibility = Visibility.Collapsed;
            _downloadCancellation?.Dispose();
            _downloadCancellation = null;
            DownloadMissingMembersButton.IsEnabled = true;
            UpdateIncompleteMembersDisplay();
        }
    }

    private void CancelMemberDownload_Click(object sender, RoutedEventArgs e) {
        _downloadCancellation?.Cancel();
    }

    private void UpdateIncompleteMembersDisplay() {
        var missingCount = _relation is null ? 0 :
            OsmRelationCompleteness.FindMissingMembers(_document.Osm, _relation).Count;
        IncompleteMembersTextBlock.Visibility = missingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (missingCount > 0) {
            IncompleteMembersTextBlock.Text = L.Format("Osm.Relation.IncompleteMembers", missingCount);
        }

        var canDownload = missingCount > 0 && _downloadMissingMembers is not null;
        DownloadMissingMembersButton.Visibility = canDownload ? Visibility.Visible : Visibility.Collapsed;
        DownloadMissingMembersButton.IsEnabled = canDownload;
    }

    private void Save_Click(object sender, RoutedEventArgs e) {
        Members = _members
            .Select(static member => new OsmRelationMember(member.Type, member.Id, member.Role.Trim()))
            .ToList();
        DialogResult = true;
    }

    private RelationMemberRow CreateRow(OsmRelationMember member) {
        return new RelationMemberRow(member.Type, member.Id, member.Role, DescribeMember(member.Type, member.Id));
    }

    private string DescribeMember(OsmRelationMemberType type, long id) {
        var feature = _document.Features.FirstOrDefault(feature =>
            feature.Osm is not null &&
            feature.Osm.PrimitiveType == RelationEditService.ToPrimitiveType(type) &&
            feature.Osm.Id == id);
        if (feature is not null) return Describe(feature);

        var member = new OsmRelationMember(type, id, "");
        return OsmRelationCompleteness.IsMemberAvailable(_document.Osm, member)
            ? id.ToString()
            : L.GetString("Osm.Relation.MemberNotDownloaded");
    }

    private string Describe(MapFeature feature) {
        if (feature.Osm is null) return "";
        var idText = feature.Osm.Id.ToString();
        if (feature.Attributes.TryGetValue("name", out var name) && !string.IsNullOrWhiteSpace(name)) {
            return $"{idText} · {name}";
        }

        if (feature.Osm.PrimitiveType == OsmPrimitiveType.Way) {
            return $"{idText} · {L.Format("Osm.Relation.WayNodeCount", feature.Points.Count())}";
        }

        if (feature.Osm.PrimitiveType == OsmPrimitiveType.Relation &&
            feature.Attributes.TryGetValue("type", out var relationType) &&
            !string.IsNullOrWhiteSpace(relationType)) {
            return $"{idText} · type={relationType}";
        }

        return idText;
    }

    private void UpdateMemberCount() {
        MemberCountTextBlock.Text = L.Format("Osm.Relation.MemberCount", _members.Count);
    }

    private static string GetRelationType(OsmRelation relation) {
        return relation.Tags.TryGetValue("type", out var type) ? type : "";
    }
}

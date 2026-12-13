using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using WPF_OpenStreetmap_Editor.Models;

namespace WPF_OpenStreetmap_Editor.Services;

public sealed class OsmApiClient(HttpClient httpClient) {
    public const string DefaultApiBaseUrl = "https://api.openstreetmap.org/";
    public const string DefaultOverpassMapUrl = "https://overpass-api.de/api/map";
    public const double MaximumDownloadArea = 0.25;
    public const double MaximumOverpassDownloadArea = 25;
    private const long MaximumDownloadBytes = 128L * 1024 * 1024;
    private const int MaximumIdsPerRequest = 170;

    public async Task<byte[]> DownloadMapAsync(string apiBaseUrl, GeoBounds bounds, CancellationToken ct = default) {
        return await DownloadMapAsync(apiBaseUrl, bounds, progress: null, ct);
    }

    public async Task<byte[]> DownloadMapAsync(
        string apiBaseUrl,
        GeoBounds bounds,
        IProgress<OsmDownloadStage>? progress,
        CancellationToken ct = default) {
        ValidateDownloadBounds(bounds);
        var query = string.Join(',', new[] {
            bounds.MinLongitude,
            bounds.MinLatitude,
            bounds.MaxLongitude,
            bounds.MaxLatitude
        }.Select(static value => value.ToString("R", CultureInfo.InvariantCulture)));

        var area = GetArea(bounds);
        if (area > MaximumDownloadArea) {
            progress?.Report(OsmDownloadStage.OverpassFallback);
            return await DownloadResponseAsync(new Uri($"{DefaultOverpassMapUrl}?bbox={query}"), ct);
        }

        progress?.Report(OsmDownloadStage.StandardApi);
        try {
            return await DownloadResponseAsync(CreateUri(apiBaseUrl, $"api/0.6/map?bbox={query}"), ct);
        } catch (HttpRequestException ex) when (CanFallbackToOverpass(ex.StatusCode)) {
            Logger.Error("OSM map API rejected the selected bounds; retrying with Overpass", ex);
            progress?.Report(OsmDownloadStage.OverpassFallback);
            try {
                return await DownloadResponseAsync(new Uri($"{DefaultOverpassMapUrl}?bbox={query}"), ct);
            } catch (Exception fallbackError) when (fallbackError is not OperationCanceledException) {
                throw new OsmDownloadFallbackException(ex, fallbackError);
            }
        }
    }

    public async Task<OsmPrimitiveDownloadResult> DownloadPrimitivesAsync(
        string apiBaseUrl,
        IEnumerable<OsmRelationMember> requestedMembers,
        CancellationToken ct = default) {
        ArgumentNullException.ThrowIfNull(requestedMembers);
        var requested = requestedMembers
            .Where(static member => member.Id > 0)
            .Select(static member => (member.Type, member.Id))
            .Distinct()
            .ToList();
        if (requested.Count == 0) return new OsmPrimitiveDownloadResult("<osm version=\"0.6\" />", []);

        var downloaded = new Dictionary<(OsmRelationMemberType Type, long Id), XElement>();
        var missing = new HashSet<(OsmRelationMemberType Type, long Id)>();
        foreach (var type in Enum.GetValues<OsmRelationMemberType>()) {
            await FetchPrimitiveIdsAsync(
                apiBaseUrl,
                type,
                requested.Where(item => item.Type == type).Select(static item => item.Id),
                downloaded,
                missing,
                ct);
        }

        var wayNodeIds = downloaded
            .Where(static item => item.Key.Type == OsmRelationMemberType.Way)
            .SelectMany(static item => item.Value.Elements("nd"))
            .Select(static element => long.TryParse(element.Attribute("ref")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(static id => id > 0)
            .Distinct()
            .ToList();
        await FetchPrimitiveIdsAsync(apiBaseUrl, OsmRelationMemberType.Node, wayNodeIds, downloaded, missing, ct);

        var root = new XElement("osm", new XAttribute("version", "0.6"), new XAttribute("generator", "WPF-OpenStreetmap-Editor"));
        foreach (var primitive in downloaded.Values) root.Add(new XElement(primitive));
        return new OsmPrimitiveDownloadResult(new XDocument(root).ToString(), missing
            .Select(static item => new OsmRelationMember(item.Type, item.Id, ""))
            .ToList());
    }

    public async Task<string> DownloadChangesetAsync(string apiBaseUrl, long changesetId, CancellationToken ct = default) {
        if (changesetId <= 0) throw new ArgumentOutOfRangeException(nameof(changesetId));
        var bytes = await DownloadPrimitiveResponseAsync(
            CreateUri(apiBaseUrl, $"api/0.6/changeset/{changesetId}/download"),
            ct);
        return Encoding.UTF8.GetString(bytes);
    }

    public async Task<string> DownloadPrimitiveHistoryAsync(
        string apiBaseUrl,
        OsmRelationMemberType type,
        long id,
        CancellationToken ct = default) {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        var primitiveType = type switch {
            OsmRelationMemberType.Node => "node",
            OsmRelationMemberType.Way => "way",
            OsmRelationMemberType.Relation => "relation",
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        var bytes = await DownloadPrimitiveResponseAsync(
            CreateUri(apiBaseUrl, $"api/0.6/{primitiveType}/{id}/history"),
            ct);
        return Encoding.UTF8.GetString(bytes);
    }

    private async Task FetchPrimitiveIdsAsync(
        string apiBaseUrl,
        OsmRelationMemberType type,
        IEnumerable<long> ids,
        Dictionary<(OsmRelationMemberType Type, long Id), XElement> downloaded,
        ISet<(OsmRelationMemberType Type, long Id)> missing,
        CancellationToken ct) {
        var uniqueIds = ids.Where(static id => id > 0).Distinct().ToList();
        for (var offset = 0; offset < uniqueIds.Count; offset += MaximumIdsPerRequest) {
            ct.ThrowIfCancellationRequested();
            var batch = uniqueIds.Skip(offset).Take(MaximumIdsPerRequest).ToList();
            try {
                var pluralType = type switch {
                    OsmRelationMemberType.Node => "nodes",
                    OsmRelationMemberType.Way => "ways",
                    OsmRelationMemberType.Relation => "relations",
                    _ => throw new ArgumentOutOfRangeException(nameof(type))
                };
                var query = string.Join(',', batch);
                var bytes = await DownloadPrimitiveResponseAsync(
                    CreateUri(apiBaseUrl, $"api/0.6/{pluralType}?{pluralType}={query}"),
                    ct);
                var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
                using var stream = new MemoryStream(bytes, writable: false);
                using var reader = System.Xml.XmlReader.Create(stream, settings);
                var response = XDocument.Load(reader);
                foreach (var element in response.Root?.Elements() ?? []) {
                    if (!TryParsePrimitiveIdentity(element, out var primitiveType, out var id)) continue;
                    downloaded[(primitiveType, id)] = new XElement(element);
                }
            } catch (OsmApiException ex) when (IsMissingPrimitiveStatus(ex.ResponseStatusCode) && batch.Count > 1) {
                var middle = batch.Count / 2;
                await FetchPrimitiveIdsAsync(apiBaseUrl, type, batch.Take(middle), downloaded, missing, ct);
                await FetchPrimitiveIdsAsync(apiBaseUrl, type, batch.Skip(middle), downloaded, missing, ct);
            } catch (OsmApiException ex) when (IsMissingPrimitiveStatus(ex.ResponseStatusCode) && batch.Count == 1) {
                missing.Add((type, batch[0]));
            }
        }
    }

    private async Task<byte[]> DownloadPrimitiveResponseAsync(Uri uri, CancellationToken ct) {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("WPF-OpenStreetmap-Editor/0.1");
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.Content.Headers.ContentLength > MaximumDownloadBytes) {
            throw new SpatialDataLimitException("OSM 成员下载响应超过 128 MB 安全上限。");
        }

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true) {
            var read = await input.ReadAsync(buffer, ct);
            if (read == 0) break;
            if (output.Length + read > MaximumDownloadBytes) {
                throw new SpatialDataLimitException("OSM 成员下载响应超过 128 MB 安全上限。");
            }
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        if (!response.IsSuccessStatusCode) {
            throw new OsmApiException(response.StatusCode, Encoding.UTF8.GetString(output.ToArray()));
        }
        return output.ToArray();
    }

    private static bool TryParsePrimitiveIdentity(XElement element, out OsmRelationMemberType type, out long id) {
        type = element.Name.LocalName switch {
            "node" => OsmRelationMemberType.Node,
            "way" => OsmRelationMemberType.Way,
            "relation" => OsmRelationMemberType.Relation,
            _ => (OsmRelationMemberType)(-1)
        };
        if (!Enum.IsDefined(type)) {
            id = 0;
            return false;
        }

        return long.TryParse(
            element.Attribute("id")?.Value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out id);
    }

    private async Task<byte[]> DownloadResponseAsync(Uri uri, CancellationToken ct) {
        using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumDownloadBytes) {
            throw new SpatialDataLimitException("OSM 下载响应超过 128 MB 安全上限，请缩小框选区域。");
        }

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true) {
            var read = await input.ReadAsync(buffer, ct);
            if (read == 0) break;
            if (output.Length + read > MaximumDownloadBytes) {
                throw new SpatialDataLimitException("OSM 下载响应超过 128 MB 安全上限，请缩小框选区域。");
            }
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return output.ToArray();
    }

    public async Task<string> GetUserDisplayNameAsync(
        string apiBaseUrl,
        string accessToken,
        CancellationToken ct = default) {
        return await GetUserDisplayNameAsync(
            apiBaseUrl,
            new OsmAccountCredential(OsmAuthenticationMethod.OAuth2, "", accessToken),
            ct);
    }

    public async Task<string> GetUserDisplayNameAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        CancellationToken ct = default) {
        using var request = CreateAuthorizedRequest(HttpMethod.Get, apiBaseUrl, "api/0.6/user/details", credential);
        using var response = await httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return xml.Descendants("user").FirstOrDefault()?.Attribute("display_name")?.Value ?? "已验证账号";
    }

    public async Task<long> CreateChangesetAsync(
        string apiBaseUrl,
        string accessToken,
        string comment,
        CancellationToken ct = default) {
        return await CreateChangesetAsync(
            apiBaseUrl,
            new OsmAccountCredential(OsmAuthenticationMethod.OAuth2, "", accessToken),
            comment,
            source: null,
            reviewRequested: false,
            ct);
    }

    public async Task<long> CreateChangesetAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        string comment,
        CancellationToken ct = default) {
        return await CreateChangesetAsync(apiBaseUrl, credential, comment, source: null, reviewRequested: false, ct);
    }

    public Task<long> CreateChangesetAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        string comment,
        string? source = null,
        bool reviewRequested = false,
        CancellationToken ct = default) {
        return CreateChangesetCoreAsync(apiBaseUrl, credential, comment, source, reviewRequested, null, ct);
    }

    public Task<long> CreateRevertChangesetAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        long revertedChangesetId,
        string comment,
        CancellationToken ct = default) {
        if (revertedChangesetId <= 0) throw new ArgumentOutOfRangeException(nameof(revertedChangesetId));
        return CreateChangesetCoreAsync(
            apiBaseUrl,
            credential,
            comment,
            source: null,
            reviewRequested: false,
            new Dictionary<string, string>(StringComparer.Ordinal) {
                ["reverts"] = revertedChangesetId.ToString(CultureInfo.InvariantCulture)
            },
            ct);
    }

    private async Task<long> CreateChangesetCoreAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        string comment,
        string? source,
        bool reviewRequested,
        IReadOnlyDictionary<string, string>? additionalTags,
        CancellationToken ct) {
        var createdBy = $"WPF-OpenStreetmap-Editor-{HelpContentService.GetVersionText(typeof(OsmApiClient).Assembly)}";
        var changeset = new XElement(
            "changeset",
            new XElement("tag", new XAttribute("k", "created_by"), new XAttribute("v", createdBy)),
            new XElement("tag", new XAttribute("k", "comment"), new XAttribute("v", comment)));
        if (!string.IsNullOrWhiteSpace(source)) {
            changeset.Add(new XElement("tag", new XAttribute("k", "source"), new XAttribute("v", source.Trim())));
        }
        if (reviewRequested) {
            changeset.Add(new XElement("tag", new XAttribute("k", "review_requested"), new XAttribute("v", "yes")));
        }
        if (additionalTags is not null) {
            foreach (var (key, value) in additionalTags) {
                changeset.Add(new XElement("tag", new XAttribute("k", key), new XAttribute("v", value)));
            }
        }

        var body = new XDocument(new XElement("osm", changeset)).ToString();
        using var request = CreateAuthorizedRequest(HttpMethod.Put, apiBaseUrl, "api/0.6/changeset/create", credential, body);
        using var response = await httpClient.SendAsync(request, ct);
        await EnsureSuccessStatusCodeAsync(response, ct);
        var text = (await response.Content.ReadAsStringAsync(ct)).Trim();
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new InvalidDataException("OSM API 返回了无效的变更集 ID。");
    }

    public async Task<string> UploadChangesAsync(
        string apiBaseUrl,
        string accessToken,
        long changesetId,
        string changeXml,
        CancellationToken ct = default) {
        return await UploadChangesAsync(
            apiBaseUrl,
            new OsmAccountCredential(OsmAuthenticationMethod.OAuth2, "", accessToken),
            changesetId,
            changeXml,
            ct);
    }

    public async Task<string> UploadChangesAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        long changesetId,
        string changeXml,
        CancellationToken ct = default) {
        var relativePath = $"api/0.6/changeset/{changesetId}/upload";
        using var request = CreateAuthorizedRequest(HttpMethod.Post, apiBaseUrl, relativePath, credential, changeXml);
        using var response = await httpClient.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.RequestEntityTooLarge) {
            await EnsureSuccessStatusCodeAsync(response, ct);
            return await response.Content.ReadAsStringAsync(ct);
        }

        var originalErrorBody = await response.Content.ReadAsStringAsync(ct);
        Logger.Error($"OSM upload request returned HTTP 413 before gzip retry; responseBody={originalErrorBody}");
        using var compressedRequest = await CreateCompressedUploadRequestAsync(apiBaseUrl, relativePath, credential, changeXml, ct);
        using var compressedResponse = await httpClient.SendAsync(compressedRequest, ct);
        var compressedResponseBody = await compressedResponse.Content.ReadAsStringAsync(ct);
        Logger.Info($"OSM gzip upload retry returned HTTP {(int)compressedResponse.StatusCode}; responseBody={compressedResponseBody}");
        if (compressedResponse.StatusCode is HttpStatusCode.UnsupportedMediaType or HttpStatusCode.NotImplemented) {
            throw new OsmApiException(response.StatusCode, originalErrorBody);
        }

        if (!compressedResponse.IsSuccessStatusCode) {
            throw new OsmApiException(compressedResponse.StatusCode, compressedResponseBody);
        }
        return compressedResponseBody;
    }

    public async Task CloseChangesetAsync(
        string apiBaseUrl,
        string accessToken,
        long changesetId,
        CancellationToken ct = default) {
        await CloseChangesetAsync(
            apiBaseUrl,
            new OsmAccountCredential(OsmAuthenticationMethod.OAuth2, "", accessToken),
            changesetId,
            ct);
    }

    public async Task CloseChangesetAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        long changesetId,
        CancellationToken ct = default) {
        using var request = CreateAuthorizedRequest(
            HttpMethod.Put,
            apiBaseUrl,
            $"api/0.6/changeset/{changesetId}/close",
            credential);
        using var response = await httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    public static void ValidateBounds(GeoBounds bounds) {
        ValidateCoordinates(bounds);
        var area = GetArea(bounds);
        if (area > MaximumDownloadArea) {
            throw new InvalidDataException($"框选区域面积为 {area:0.####} 平方度，超过 OSM API 的 {MaximumDownloadArea:0.##} 平方度限制。");
        }
    }

    public static void ValidateDownloadBounds(GeoBounds bounds) {
        ValidateCoordinates(bounds);
        var area = GetArea(bounds);
        if (area > MaximumOverpassDownloadArea) {
            throw new InvalidDataException(
                $"框选区域面积为 {area:0.####} 平方度，超过可安全下载的 {MaximumOverpassDownloadArea:0.##} 平方度上限。请缩小范围后重试。");
        }
    }

    public static bool RequiresOverpassFallback(GeoBounds bounds) {
        ValidateCoordinates(bounds);
        return GetArea(bounds) > MaximumDownloadArea;
    }

    private static void ValidateCoordinates(GeoBounds bounds) {
        if (!bounds.IsValid || bounds.MinLongitude < -180 || bounds.MaxLongitude > 180 ||
            bounds.MinLatitude < -90 || bounds.MaxLatitude > 90 ||
            bounds.MinLongitude == bounds.MaxLongitude || bounds.MinLatitude == bounds.MaxLatitude) {
            throw new InvalidDataException("OSM 下载范围无效。");
        }
    }

    private static double GetArea(GeoBounds bounds) {
        return (bounds.MaxLongitude - bounds.MinLongitude) * (bounds.MaxLatitude - bounds.MinLatitude);
    }

    private static bool IsMissingPrimitiveStatus(HttpStatusCode statusCode) {
        return statusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
    }

    private static bool CanFallbackToOverpass(HttpStatusCode? statusCode) {
        return statusCode is HttpStatusCode.BadRequest or
            HttpStatusCode.RequestEntityTooLarge or
            HttpStatusCode.RequestUriTooLong;
    }

    private static async Task EnsureSuccessStatusCodeAsync(HttpResponseMessage response, CancellationToken ct) {
        if (response.IsSuccessStatusCode) return;

        var responseBody = await response.Content.ReadAsStringAsync(ct);
        throw new OsmApiException(response.StatusCode, responseBody);
    }

    private static async Task<HttpRequestMessage> CreateCompressedUploadRequestAsync(
        string apiBaseUrl,
        string relativePath,
        OsmAccountCredential credential,
        string changeXml,
        CancellationToken ct) {
        await using var compressedBody = new MemoryStream();
        await using (var gzip = new GZipStream(compressedBody, CompressionLevel.Optimal, leaveOpen: true)) {
            var bytes = Encoding.UTF8.GetBytes(changeXml);
            await gzip.WriteAsync(bytes, ct);
        }

        var request = CreateAuthorizedRequest(HttpMethod.Post, apiBaseUrl, relativePath, credential);
        request.Content = new ByteArrayContent(compressedBody.ToArray());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
        request.Content.Headers.ContentEncoding.Add("gzip");
        return request;
    }

    private static HttpRequestMessage CreateAuthorizedRequest(
        HttpMethod method,
        string apiBaseUrl,
        string relativePath,
        OsmAccountCredential credential,
        string? body = null) {
        var request = new HttpRequestMessage(method, CreateUri(apiBaseUrl, relativePath));
        credential.ApplyTo(request);
        request.Headers.UserAgent.ParseAdd("WPF-OpenStreetmap-Editor/0.1");
        if (body is not null) request.Content = new StringContent(body, new UTF8Encoding(false), "text/xml");
        return request;
    }

    private static Uri CreateUri(string apiBaseUrl, string relativePath) {
        var account = new OsmAccount { DisplayName = "API", ApiBaseUrl = apiBaseUrl };
        OsmAccountStore.Validate(account);
        var baseUri = new Uri(apiBaseUrl.EndsWith('/') ? apiBaseUrl : apiBaseUrl + "/");
        return new Uri(baseUri, relativePath);
    }
}

public sealed record OsmPrimitiveDownloadResult(string Xml, IReadOnlyList<OsmRelationMember> MissingMembers);

public enum OsmDownloadStage {
    StandardApi,
    OverpassFallback,
    Importing
}

public sealed class OsmDownloadFallbackException(Exception standardApiError, Exception fallbackError)
    : Exception("OSM 标准接口和 Overpass 回退接口均未能下载该区域。", fallbackError) {
    public Exception StandardApiError { get; } = standardApiError;
}

public sealed class OsmApiException(HttpStatusCode statusCode, string responseBody)
    : HttpRequestException($"OSM API returned HTTP {(int)statusCode}.", null, statusCode) {
    public HttpStatusCode ResponseStatusCode { get; } = statusCode;
    public string ResponseBody { get; } = responseBody;
    public string? UploadBatchLabel { get; private set; }
    public string? UploadBatchOperation { get; private set; }
    public string? UploadBatchObjects { get; private set; }
    public int? UploadBatchObjectCount { get; private set; }
    public int? UploadBatchXmlBytes { get; private set; }
    public string? UploadSuccessfulBatches { get; private set; }
    public bool IsChangesetBoundingBoxLimitExceeded =>
        ResponseStatusCode == HttpStatusCode.RequestEntityTooLarge &&
        ResponseBody.Contains("Changeset bounding box size limit exceeded", StringComparison.OrdinalIgnoreCase);

    internal void SetUploadBatchContext(
        string label,
        string operation,
        string objects,
        int objectCount,
        int xmlBytes,
        string successfulBatches = "") {
        UploadBatchLabel = label;
        UploadBatchOperation = operation;
        UploadBatchObjects = objects;
        UploadBatchObjectCount = objectCount;
        UploadBatchXmlBytes = xmlBytes;
        UploadSuccessfulBatches = successfulBatches;
    }

    public bool IsInsufficientWritePermission => ResponseStatusCode == HttpStatusCode.Forbidden ||
        ResponseBody.Contains("write_api", StringComparison.OrdinalIgnoreCase) ||
        (ResponseBody.Contains("write", StringComparison.OrdinalIgnoreCase) &&
            (ResponseBody.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
             ResponseBody.Contains("scope", StringComparison.OrdinalIgnoreCase) ||
             ResponseBody.Contains("access", StringComparison.OrdinalIgnoreCase))) ||
        (ResponseBody.Contains("insufficient", StringComparison.OrdinalIgnoreCase) &&
            (ResponseBody.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
             ResponseBody.Contains("scope", StringComparison.OrdinalIgnoreCase)));
}

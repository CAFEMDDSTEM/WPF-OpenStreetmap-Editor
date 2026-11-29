using System.IO;
using System.Text;
using WPF_OpenStreetmap_Editor.Models;

namespace WPF_OpenStreetmap_Editor.Services;

public sealed record OsmRelationMemberDownloadResult(
    int DownloadedPrimitiveCount,
    IReadOnlyList<OsmRelationMember> StillMissingMembers);

public sealed class OsmRelationMemberDownloadService(OsmApiClient api) {
    public async Task<OsmRelationMemberDownloadResult> DownloadMissingMembersAsync(
        MapDocument document,
        long relationId,
        string apiBaseUrl,
        CancellationToken ct = default) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiBaseUrl);
        var dataset = document.Osm ?? throw new InvalidOperationException("The document does not contain OSM data.");
        if (!dataset.Relations.TryGetValue(relationId, out var relation)) {
            throw new InvalidOperationException($"Relation {relationId} is not present in the document.");
        }

        var missingMembers = OsmRelationCompleteness.FindMissingMembers(dataset, relation);
        if (missingMembers.Count == 0) return new OsmRelationMemberDownloadResult(0, []);

        var relationFeature = document.Features.FirstOrDefault(feature =>
            feature.Osm?.PrimitiveType == OsmPrimitiveType.Relation && feature.Osm.Id == relationId);
        var geometryBeforeDownload = OsmDocumentSync.CreateRelationFeature(dataset, relation);
        var canRefreshGeometry = relationFeature is not null && geometryBeforeDownload is not null &&
            GeometryEquals(relationFeature, geometryBeforeDownload);
        var response = await api.DownloadPrimitivesAsync(apiBaseUrl, missingMembers, ct);
        ct.ThrowIfCancellationRequested();
        var imported = OsmSpatialFormat.ReadXml(
            Encoding.UTF8.GetBytes(response.Xml),
            new SpatialImportOptions(),
            progress: null,
            ct);
        var downloaded = imported.Osm ?? throw new InvalidDataException("OSM member response did not contain a dataset.");
        var baseline = document.OriginalOsm;
        var inserted = 0;
        inserted += Merge(downloaded.Nodes, dataset.Nodes, baseline?.Nodes);
        inserted += Merge(downloaded.Ways, dataset.Ways, baseline?.Ways);
        inserted += Merge(downloaded.Relations, dataset.Relations, baseline?.Relations);

        foreach (var feature in imported.Features) {
            if (document.Features.Any(existing =>
                existing.Osm?.PrimitiveType == feature.Osm?.PrimitiveType &&
                existing.Osm?.Id == feature.Osm?.Id)) {
                continue;
            }
            if (document.Features.All(existing => !string.Equals(existing.Id, feature.Id, StringComparison.Ordinal))) {
                document.Features.Add(feature);
            }
        }

        if (canRefreshGeometry && relationFeature is not null) {
            var refreshedGeometry = OsmDocumentSync.CreateRelationFeature(dataset, relation);
            if (refreshedGeometry is not null) {
                relationFeature.GeometryType = refreshedGeometry.GeometryType;
                relationFeature.Parts.Clear();
                foreach (var part in refreshedGeometry.Parts) relationFeature.Parts.Add(part.ToList());
                relationFeature.InvalidateGeometry();
            }
        }

        document.InvalidateSpatialIndex();
        var stillMissing = OsmRelationCompleteness.FindMissingMembers(dataset, relation);
        return new OsmRelationMemberDownloadResult(inserted, stillMissing);
    }

    private static bool GeometryEquals(MapFeature left, MapFeature right) {
        return left.GeometryType == right.GeometryType &&
            left.Parts.Count == right.Parts.Count &&
            left.Parts.Zip(right.Parts).All(static pair => pair.First.SequenceEqual(pair.Second));
    }

    private static int Merge<T>(
        IReadOnlyDictionary<long, T> incoming,
        IDictionary<long, T> current,
        IDictionary<long, T>? baseline) where T : class {
        var inserted = 0;
        foreach (var (id, primitive) in incoming) {
            if (!current.TryAdd(id, primitive)) continue;
            baseline?.TryAdd(id, primitive);
            inserted++;
        }
        return inserted;
    }
}

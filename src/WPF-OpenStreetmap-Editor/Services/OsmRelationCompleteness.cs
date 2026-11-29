using System.Globalization;
using System.IO;
using System.Xml.Linq;
using WPF_OpenStreetmap_Editor.Models;

namespace WPF_OpenStreetmap_Editor.Services;

public sealed record IncompleteRelationUpload(long RelationId, int MissingMemberCount);

public sealed record IncompleteRelationUploadReport(IReadOnlyList<IncompleteRelationUpload> Relations) {
    public bool HasIncompleteRelations => Relations.Count > 0;

    public int MissingMemberCount => Relations.Sum(static relation => relation.MissingMemberCount);
}

public static class OsmRelationCompleteness {
    public static IReadOnlyList<OsmRelationMember> FindMissingMembers(OsmDataset? dataset, OsmRelation relation) {
        ArgumentNullException.ThrowIfNull(relation);
        return relation.Members
            .Where(member => !IsMemberAvailable(dataset, member))
            .ToList();
    }

    public static IncompleteRelationUploadReport FindIncompleteUploadedRelations(
        MapDocument document,
        OsmChangeBuildResult build) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(build);

        var root = XDocument.Parse(build.Xml).Root ?? throw new InvalidDataException("OSM change document has no root element.");
        var relationIds = root.Elements()
            .Where(static operation => operation.Name.LocalName is "create" or "modify")
            .SelectMany(static operation => operation.Elements("relation"))
            .Select(static relation => long.TryParse(
                relation.Attribute("id")?.Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var id) ? id : (long?)null)
            .Where(static id => id.HasValue)
            .Select(static id => id!.Value)
            .Distinct()
            .Order()
            .ToList();

        var issues = new List<IncompleteRelationUpload>();
        foreach (var relationId in relationIds) {
            var missingMemberIds = new HashSet<(OsmRelationMemberType Type, long Id)>();
            if (document.OriginalOsm?.Relations.TryGetValue(relationId, out var originalRelation) == true) {
                AddMissingMemberIds(document.OriginalOsm, originalRelation, missingMemberIds);
            }
            if (build.Dataset.Relations.TryGetValue(relationId, out var currentRelation)) {
                AddMissingMemberIds(build.Dataset, currentRelation, missingMemberIds);
            }

            if (missingMemberIds.Count > 0) {
                issues.Add(new IncompleteRelationUpload(relationId, missingMemberIds.Count));
            }
        }

        return new IncompleteRelationUploadReport(issues);
    }

    public static bool IsMemberAvailable(OsmDataset? dataset, OsmRelationMember member) {
        if (dataset is null) return false;

        return member.Type switch {
            OsmRelationMemberType.Node => dataset.Nodes.ContainsKey(member.Id),
            OsmRelationMemberType.Way => dataset.Ways.ContainsKey(member.Id),
            OsmRelationMemberType.Relation => dataset.Relations.ContainsKey(member.Id),
            _ => false
        };
    }

    private static void AddMissingMemberIds(
        OsmDataset dataset,
        OsmRelation relation,
        ISet<(OsmRelationMemberType Type, long Id)> missingMemberIds) {
        foreach (var member in FindMissingMembers(dataset, relation)) {
            missingMemberIds.Add((member.Type, member.Id));
        }
    }
}

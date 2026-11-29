using System.Xml.Linq;
using WPF_OpenStreetmap_Editor.Models;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Tests.Services;

public class OsmRelationCompletenessTests {
    [Fact]
    public void FindIncompleteUploadedRelations_ReportsChangedRelationWithUnavailableMembers() {
        var (document, relationFeature, _) = CreateDocument();
        relationFeature.Attributes["name"] = "Updated area";

        var build = OsmChangeSerializer.Build(document, 99);
        var report = OsmRelationCompleteness.FindIncompleteUploadedRelations(document, build);
        var uploadedRelation = Assert.Single(XDocument.Parse(build.Xml).Root!.Element("modify")!.Elements("relation"));

        var incompleteRelation = Assert.Single(report.Relations);
        Assert.Equal(20, incompleteRelation.RelationId);
        Assert.Equal(1, incompleteRelation.MissingMemberCount);
        Assert.Contains(uploadedRelation.Elements("member"), member => member.Attribute("ref")?.Value == "99");
    }

    [Fact]
    public void FindIncompleteUploadedRelations_IgnoresUnmodifiedIncompleteRelation() {
        var (document, _, _) = CreateDocument();
        var build = OsmChangeSerializer.Build(document, 99);

        var report = OsmRelationCompleteness.FindIncompleteUploadedRelations(document, build);

        Assert.False(report.HasIncompleteRelations);
        Assert.Empty(report.Relations);
    }

    [Fact]
    public void FindIncompleteUploadedRelations_ReportsMembersRemovedFromIncompleteRelation() {
        var (document, _, relation) = CreateDocument();
        relation.Members.RemoveAt(1);

        var build = OsmChangeSerializer.Build(document, 99);
        var report = OsmRelationCompleteness.FindIncompleteUploadedRelations(document, build);

        var incompleteRelation = Assert.Single(report.Relations);
        Assert.Equal(20, incompleteRelation.RelationId);
        Assert.Equal(1, incompleteRelation.MissingMemberCount);
    }

    private static (MapDocument Document, MapFeature RelationFeature, OsmRelation Relation) CreateDocument() {
        var document = new MapDocument {
            Osm = new OsmDataset()
        };
        document.Osm.Nodes[1] = new OsmNode { Id = 1, Version = 1, Point = new GeoPoint(1, 1) };
        document.Osm.Nodes[2] = new OsmNode { Id = 2, Version = 1, Point = new GeoPoint(2, 1) };
        document.Osm.Nodes[3] = new OsmNode { Id = 3, Version = 1, Point = new GeoPoint(2, 2) };
        document.Osm.Ways[10] = new OsmWay { Id = 10, Version = 1, NodeIds = [1, 2, 3, 1] };
        var relation = new OsmRelation {
            Id = 20,
            Version = 3,
            Members = [
                new OsmRelationMember(OsmRelationMemberType.Way, 10, "outer"),
                new OsmRelationMember(OsmRelationMemberType.Way, 99, "inner")
            ],
            Tags = new Dictionary<string, string>(StringComparer.Ordinal) {
                ["type"] = "multipolygon",
                ["name"] = "Area"
            }
        };
        document.Osm.Relations[relation.Id] = relation;
        var relationFeature = OsmDocumentSync.CreateRelationFeature(document.Osm, relation)!;
        document.Features.Add(relationFeature);
        document.MarkClean();
        return (document, relationFeature, relation);
    }
}

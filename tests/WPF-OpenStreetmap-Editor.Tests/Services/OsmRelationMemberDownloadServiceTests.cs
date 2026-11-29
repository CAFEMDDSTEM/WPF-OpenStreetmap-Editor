using System.Net;
using WPF_OpenStreetmap_Editor.Models;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Tests.Services;

public class OsmRelationMemberDownloadServiceTests {
    [Fact]
    public async Task DownloadMissingMembersAsync_MergesWayAndNodesIntoCurrentAndOriginalData() {
        var document = CreateDocument();
        var handler = new CapturingHttpHandler(request => {
            var path = request.RequestUri!.PathAndQuery;
            if (path.Contains("/ways?ways=100", StringComparison.Ordinal)) {
                return XmlResponse("<osm><way id='100' version='4'><nd ref='1'/><nd ref='2'/><tag k='highway' v='service'/></way></osm>");
            }
            if (path.Contains("/nodes?nodes=1,2", StringComparison.Ordinal)) {
                return XmlResponse("<osm><node id='1' version='2' lat='1' lon='1'/><node id='2' version='3' lat='2' lon='2'/></osm>");
            }
            throw new InvalidOperationException($"Unexpected request: {path}");
        });
        var service = new OsmRelationMemberDownloadService(new OsmApiClient(new HttpClient(handler)));

        var result = await service.DownloadMissingMembersAsync(document, 20, "http://127.0.0.1/");

        Assert.Equal(3, result.DownloadedPrimitiveCount);
        Assert.Empty(result.StillMissingMembers);
        Assert.Contains(100, document.Osm!.Ways.Keys);
        Assert.Contains(100, document.OriginalOsm!.Ways.Keys);
        Assert.Contains(1, document.Osm.Nodes.Keys);
        Assert.Contains(2, document.Osm.Nodes.Keys);
        Assert.Contains(document.Features, feature => feature.Osm?.PrimitiveType == OsmPrimitiveType.Way && feature.Osm.Id == 100);
        Assert.Equal(new OsmRelationMember(OsmRelationMemberType.Way, 100, "outer"), document.Osm.Relations[20].Members[0]);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public async Task DownloadMissingMembersAsync_RefreshesUnchangedMultipolygonGeometry() {
        var document = new MapDocument { Osm = new OsmDataset() };
        document.Osm.Nodes[1] = new OsmNode { Id = 1, Point = new GeoPoint(1, 1) };
        document.Osm.Nodes[2] = new OsmNode { Id = 2, Point = new GeoPoint(2, 1) };
        document.Osm.Nodes[3] = new OsmNode { Id = 3, Point = new GeoPoint(2, 2) };
        document.Osm.Ways[10] = new OsmWay { Id = 10, NodeIds = [1, 2, 3, 1] };
        var relation = new OsmRelation {
            Id = 20,
            Members = [
                new OsmRelationMember(OsmRelationMemberType.Way, 10, "outer"),
                new OsmRelationMember(OsmRelationMemberType.Way, 100, "outer")
            ],
            Tags = new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = "multipolygon", ["landuse"] = "forest" }
        };
        document.Osm.Relations[relation.Id] = relation;
        var relationFeature = OsmDocumentSync.CreateRelationFeature(document.Osm, relation)!;
        document.Features.Add(relationFeature);
        document.MarkClean();
        Assert.Single(relationFeature.Parts);

        var handler = new CapturingHttpHandler(request => request.RequestUri!.PathAndQuery switch {
            "/api/0.6/ways?ways=100" => XmlResponse("<osm><way id='100' version='1'><nd ref='4'/><nd ref='5'/><nd ref='6'/><nd ref='4'/></way></osm>"),
            "/api/0.6/nodes?nodes=4,5,6" => XmlResponse("<osm><node id='4' lat='3' lon='3'/><node id='5' lat='4' lon='3'/><node id='6' lat='4' lon='4'/></osm>"),
            var path => throw new InvalidOperationException($"Unexpected request: {path}")
        });
        var service = new OsmRelationMemberDownloadService(new OsmApiClient(new HttpClient(handler)));

        var result = await service.DownloadMissingMembersAsync(document, 20, "http://127.0.0.1/");

        Assert.Equal(4, result.DownloadedPrimitiveCount);
        Assert.Equal(2, relationFeature.Parts.Count);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public async Task DownloadMissingMembersAsync_ReturnsMissingObjectsWithoutRemovingReferences() {
        var document = CreateDocument();
        var handler = new CapturingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var service = new OsmRelationMemberDownloadService(new OsmApiClient(new HttpClient(handler)));

        var result = await service.DownloadMissingMembersAsync(document, 20, "http://127.0.0.1/");

        var stillMissing = Assert.Single(result.StillMissingMembers);
        Assert.Equal(new OsmRelationMember(OsmRelationMemberType.Way, 100, "outer"), stillMissing);
        Assert.Equal(new OsmRelationMember(OsmRelationMemberType.Way, 100, "outer"), document.Osm!.Relations[20].Members[0]);
    }

    private static MapDocument CreateDocument() {
        var document = new MapDocument { Osm = new OsmDataset() };
        var relation = new OsmRelation {
            Id = 20,
            Version = 1,
            Members = [new OsmRelationMember(OsmRelationMemberType.Way, 100, "outer")],
            Tags = new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = "route", ["route"] = "bus" }
        };
        document.Osm.Relations[relation.Id] = relation;
        document.Features.Add(new MapFeature {
            Id = "osm-relation-20",
            GeometryType = MapGeometryType.LineString,
            Parts = [[new GeoPoint(1, 1), new GeoPoint(2, 2)]],
            Attributes = OsmDataset.CopyTags(relation.Tags),
            Osm = new OsmFeatureMetadata { PrimitiveType = OsmPrimitiveType.Relation, Id = 20, Version = 1 }
        });
        document.MarkClean();
        return document;
    }

    private static HttpResponseMessage XmlResponse(string xml) {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml) };
    }

    private sealed class CapturingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            return Task.FromResult(responseFactory(request));
        }
    }
}

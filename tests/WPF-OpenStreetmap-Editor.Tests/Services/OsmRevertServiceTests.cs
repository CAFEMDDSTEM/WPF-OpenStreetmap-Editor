using System.Net;
using System.Net.Http;
using System.Xml.Linq;
using WPF_OpenStreetmap_Editor.Models;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Tests.Services;

public class OsmRevertServiceTests {
    [Fact]
    public async Task PrepareAsync_InvertsCreatedModifiedAndDeletedPrimitives() {
        var handler = new CapturingHttpHandler(request => request.RequestUri!.AbsolutePath switch {
            "/api/0.6/changeset/10/download" => XmlResponse("""
                <osmChange version="0.6">
                  <create><node id="1" version="1" lat="1" lon="2" changeset="10" /></create>
                  <modify>
                    <old><node id="2" version="3" lat="1" lon="2" changeset="9"><tag k="name" v="old" /></node></old>
                    <new><node id="2" version="4" lat="1" lon="2" changeset="10"><tag k="name" v="new" /></node></new>
                  </modify>
                  <delete><node id="3" version="8" lat="1" lon="2" changeset="9" /></delete>
                </osmChange>
                """),
            "/api/0.6/nodes" => XmlResponse("""
                <osm version="0.6">
                  <node id="1" version="1" lat="1" lon="2" changeset="10" />
                  <node id="2" version="4" lat="1" lon="2" changeset="10" />
                </osm>
                """),
            "/api/0.6/node/3/history" => XmlResponse(
                "<osm version=\"0.6\"><node id=\"3\" version=\"9\" visible=\"false\" changeset=\"10\" /></osm>"),
            _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}")
        });
        var service = new OsmRevertService(new OsmApiClient(new HttpClient(handler)));

        var plan = await service.PrepareAsync("http://127.0.0.1/", 10);

        Assert.Equal(3, plan.ReadyCount);
        Assert.Equal(0, plan.SkippedCount);
        var changeXml = XDocument.Parse(plan.ChangeXml);
        var delete = Assert.Single(changeXml.Root!.Elements("delete")).Elements("node").Single();
        Assert.Equal("1", delete.Attribute("id")!.Value);
        Assert.Null(delete.Attribute("if-unused"));
        var modifyNodes = Assert.Single(changeXml.Root.Elements("modify")).Elements("node").ToDictionary(
            node => node.Attribute("id")!.Value,
            StringComparer.Ordinal);
        Assert.Equal("4", modifyNodes["2"].Attribute("version")!.Value);
        Assert.Equal("old", modifyNodes["2"].Element("tag")!.Attribute("v")!.Value);
        Assert.Equal("9", modifyNodes["3"].Attribute("version")!.Value);
        Assert.Equal("true", modifyNodes["3"].Attribute("visible")!.Value);
    }

    [Fact]
    public async Task PrepareAsync_SkipsAnObjectChangedSinceTheTargetChangeset() {
        var handler = new CapturingHttpHandler(request => request.RequestUri!.AbsolutePath switch {
            "/api/0.6/changeset/11/download" => XmlResponse(
                "<osmChange version=\"0.6\"><create><node id=\"7\" version=\"1\" lat=\"1\" lon=\"2\" /></create></osmChange>"),
            "/api/0.6/nodes" => XmlResponse(
                "<osm version=\"0.6\"><node id=\"7\" version=\"2\" lat=\"1\" lon=\"2\" /></osm>"),
            _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}")
        });
        var service = new OsmRevertService(new OsmApiClient(new HttpClient(handler)));

        var plan = await service.PrepareAsync("http://127.0.0.1/", 11);

        var item = Assert.Single(plan.Items);
        Assert.False(item.IsReady);
        Assert.Equal("Osm.Revert.Status.Changed", item.StatusKey);
        Assert.Equal(0, plan.ReadyCount);
        Assert.Empty(XDocument.Parse(plan.ChangeXml).Root!.Elements());
    }

    [Fact]
    public async Task UploadAsync_TagsRevertAndUsesOneVersionCheckedChangesetUpload() {
        var requestPaths = new List<string>();
        var handler = new CapturingHttpHandler(request => {
            var path = request.RequestUri!.AbsolutePath;
            requestPaths.Add(path);
            if (path == "/api/0.6/changeset/create") {
                var tags = XDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())
                    .Descendants("tag")
                    .ToDictionary(tag => tag.Attribute("k")!.Value, tag => tag.Attribute("v")!.Value, StringComparer.Ordinal);
                Assert.Equal("12", tags["reverts"]);
                Assert.Equal("Revert changeset 12: test reason", tags["comment"]);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("50") };
            }
            if (path == "/api/0.6/changeset/50/upload") {
                var uploaded = XDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var node = Assert.Single(uploaded.Root!.Element("delete")!.Elements("node"));
                Assert.Equal("50", node.Attribute("changeset")!.Value);
                Assert.Equal("4", node.Attribute("version")!.Value);
                Assert.Null(node.Attribute("if-unused"));
                return XmlResponse("<diffResult><node old_id=\"9\" new_id=\"9\" new_version=\"5\" /></diffResult>");
            }
            if (path == "/api/0.6/changeset/50/close") return new HttpResponseMessage(HttpStatusCode.OK);
            throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
        });
        var api = new OsmApiClient(new HttpClient(handler));
        var plan = new OsmRevertPlan(
            12,
            [new OsmRevertItem(OsmRelationMemberType.Node, 9, "Osm.Revert.Action.Delete", "Osm.Revert.Status.Ready", IsReady: true)],
            "<osmChange version=\"0.6\"><delete><node id=\"9\" version=\"4\" changeset=\"0\" /></delete></osmChange>");
        var service = new OsmRevertService(api);

        var createdChangesetId = await service.UploadAsync(
            "http://127.0.0.1/",
            new OsmAccountCredential(OsmAuthenticationMethod.OAuth2, "", "token"),
            plan,
            "test reason");

        Assert.Equal(50, createdChangesetId);
        Assert.Equal([
            "/api/0.6/changeset/create",
            "/api/0.6/changeset/50/upload",
            "/api/0.6/changeset/50/close"
        ], requestPaths);
    }

    [Fact]
    public async Task UploadAsync_ReportsWhenUploadSucceededButChangesetCouldNotBeClosed() {
        var handler = new CapturingHttpHandler(request => request.RequestUri!.AbsolutePath switch {
            "/api/0.6/changeset/create" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("51") },
            "/api/0.6/changeset/51/upload" => XmlResponse(
                "<diffResult><node old_id=\"9\" new_id=\"9\" new_version=\"5\" /></diffResult>"),
            "/api/0.6/changeset/51/close" => new HttpResponseMessage(HttpStatusCode.InternalServerError) {
                Content = new StringContent("close failed")
            },
            _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}")
        });
        var service = new OsmRevertService(new OsmApiClient(new HttpClient(handler)));
        var plan = new OsmRevertPlan(
            12,
            [new OsmRevertItem(OsmRelationMemberType.Node, 9, "Osm.Revert.Action.Delete", "Osm.Revert.Status.Ready", IsReady: true)],
            "<osmChange version=\"0.6\"><delete><node id=\"9\" version=\"4\" changeset=\"0\" /></delete></osmChange>");

        var exception = await Assert.ThrowsAsync<OsmRevertCloseException>(() => service.UploadAsync(
            "http://127.0.0.1/",
            new OsmAccountCredential(OsmAuthenticationMethod.OAuth2, "", "token"),
            plan,
            "test reason"));

        Assert.Equal(51, exception.ChangesetId);
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    private static HttpResponseMessage XmlResponse(string xml) {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml) };
    }

    private sealed class CapturingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responseFactory(request));
        }
    }
}

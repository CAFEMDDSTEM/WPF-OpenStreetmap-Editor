using System.Globalization;
using System.IO;
using System.Xml.Linq;
using WPF_OpenStreetmap_Editor.Models;

namespace WPF_OpenStreetmap_Editor.Services;

public sealed record OsmRevertItem(
    OsmRelationMemberType Type,
    long Id,
    string ActionKey,
    string StatusKey,
    bool IsReady);

public sealed class OsmRevertPlan(
    long changesetId,
    IReadOnlyList<OsmRevertItem> items,
    string changeXml) {
    public long ChangesetId { get; } = changesetId;
    public IReadOnlyList<OsmRevertItem> Items { get; } = items;
    public string ChangeXml { get; } = changeXml;
    public int ReadyCount => Items.Count(static item => item.IsReady);
    public int SkippedCount => Items.Count - ReadyCount;
}

public sealed class OsmRevertCloseException(long changesetId, Exception innerException)
    : IOException("The revert was uploaded, but the changeset could not be closed.", innerException) {
    public long ChangesetId { get; } = changesetId;
}

public sealed class OsmRevertService(OsmApiClient api) {
    private const int MaximumCommentLength = 255;
    private const int MaximumConcurrentHistoryRequests = 4;
    private static readonly string[] PrimitiveNames = ["node", "way", "relation"];

    public async Task<OsmRevertPlan> PrepareAsync(
        string apiBaseUrl,
        long changesetId,
        CancellationToken ct = default) {
        if (changesetId <= 0) throw new ArgumentOutOfRangeException(nameof(changesetId));

        var changesetXml = await api.DownloadChangesetAsync(apiBaseUrl, changesetId, ct);
        var changes = ParseChangeset(changesetXml);
        if (changes.Count == 0) throw new InvalidDataException("The changeset contains no supported OSM primitives.");

        var requested = changes.Select(static change => new OsmRelationMember(change.Type, change.Id, "")).ToList();
        var downloaded = await api.DownloadPrimitivesAsync(apiBaseUrl, requested, ct);
        var current = ParsePrimitives(downloaded.Xml);
        var deletedHistory = await DownloadDeletedPrimitiveHistoryAsync(apiBaseUrl, changes, ct);
        var ready = new List<RevertCandidate>();
        var items = new List<OsmRevertItem>(changes.Count);

        foreach (var change in changes) {
            ct.ThrowIfCancellationRequested();
            var key = (change.Type, change.Id);
            current.TryGetValue(key, out var currentPrimitive);
            var isDeletedInTarget = change.IsDeleteOperation || IsExplicitlyInvisible(change.NewPrimitive);
            var expectedVersion = ReadVersion(change.NewPrimitive);

            if (change.IsDeleteOperation) {
                deletedHistory.TryGetValue(key, out currentPrimitive);
                if (currentPrimitive is not null) {
                    expectedVersion = ReadVersion(currentPrimitive);
                }
            }

            if (currentPrimitive is null ||
                ReadVersion(currentPrimitive) != expectedVersion ||
                (change.IsDeleteOperation && IsExplicitlyInvisible(change.NewPrimitive) &&
                    ReadVersion(change.NewPrimitive) != expectedVersion) ||
                IsExplicitlyInvisible(currentPrimitive) != isDeletedInTarget ||
                (change.IsDeleteOperation && !string.Equals(
                    currentPrimitive.Attribute("changeset")?.Value,
                    changesetId.ToString(CultureInfo.InvariantCulture),
                    StringComparison.Ordinal))) {
                items.Add(new OsmRevertItem(
                    change.Type,
                    change.Id,
                    GetActionKey(change),
                    currentPrimitive is null ? "Osm.Revert.Status.Missing" : "Osm.Revert.Status.Changed",
                    IsReady: false));
                continue;
            }

            if (change.OldPrimitive is null) {
                ready.Add(new RevertCandidate(change, IsDelete: true, expectedVersion));
            } else if (IsExplicitlyInvisible(change.OldPrimitive)) {
                throw new InvalidDataException("The changeset contains an unsupported invisible previous version.");
            } else {
                ready.Add(new RevertCandidate(change, IsDelete: false, expectedVersion));
            }

            items.Add(new OsmRevertItem(
                change.Type,
                change.Id,
                GetActionKey(change),
                "Osm.Revert.Status.Ready",
                IsReady: true));
        }

        return new OsmRevertPlan(changesetId, items, BuildChangeXml(ready));
    }

    public async Task<long> UploadAsync(
        string apiBaseUrl,
        OsmAccountCredential credential,
        OsmRevertPlan plan,
        string reason,
        CancellationToken ct = default) {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(plan);
        var trimmedReason = reason?.Trim();
        if (string.IsNullOrWhiteSpace(trimmedReason)) {
            throw new InvalidDataException(LocalizationService.Instance.GetString("Osm.Revert.ReasonRequired"));
        }

        var comment = $"Revert changeset {plan.ChangesetId}: {trimmedReason}";
        if (comment.Length > MaximumCommentLength) {
            throw new InvalidDataException(LocalizationService.Instance.GetString("Osm.Revert.ReasonTooLong"));
        }
        if (plan.ReadyCount == 0) throw new InvalidOperationException("The revert plan contains no safe changes to upload.");

        var changesetId = await api.CreateRevertChangesetAsync(apiBaseUrl, credential, plan.ChangesetId, comment, ct);
        Exception? uploadError = null;
        try {
            var changeXml = SetChangesetId(plan.ChangeXml, changesetId);
            var response = await api.UploadChangesAsync(apiBaseUrl, credential, changesetId, changeXml, ct);
            ValidateDiffResult(response, plan);
            return changesetId;
        } catch (Exception ex) {
            uploadError = ex;
            throw;
        } finally {
            try {
                await api.CloseChangesetAsync(apiBaseUrl, credential, changesetId, CancellationToken.None);
            } catch (Exception closeError) {
                Logger.Error($"Failed to close OSM revert changeset {changesetId}", closeError);
                if (uploadError is null) throw new OsmRevertCloseException(changesetId, closeError);
            }
        }
    }

    private static List<ChangesetPrimitive> ParseChangeset(string xml) {
        var root = ParseXml(xml).Root;
        if (root?.Name.LocalName != "osmChange") throw new InvalidDataException("The OSM changeset download has an unexpected document format.");

        var changes = new List<ChangesetPrimitive>();
        foreach (var operation in root.Elements()) {
            switch (operation.Name.LocalName) {
                case "create":
                    foreach (var primitive in operation.Elements()) {
                        changes.Add(new ChangesetPrimitive(null, RequirePrimitiveType(primitive), ReadId(primitive), primitive, IsDeleteOperation: false));
                    }
                    break;
                case "modify":
                    AddPairedChanges(operation, changes, isDeleteOperation: false);
                    break;
                case "delete":
                    var oldWrapper = operation.Element("old");
                    var newWrapper = operation.Element("new");
                    if (oldWrapper is not null && newWrapper is not null) {
                        AddPairedChanges(operation, changes, isDeleteOperation: true);
                    } else if (oldWrapper is not null && newWrapper is null) {
                        AddDeletedPrimitives(oldWrapper.Elements(), changes);
                    } else if (oldWrapper is null && newWrapper is null) {
                        AddDeletedPrimitives(operation.Elements(), changes);
                    } else {
                        throw new InvalidDataException("The OSM changeset download contains a deleted primitive without its previous version.");
                    }
                    break;
                default:
                    throw new InvalidDataException("The OSM changeset download contains an unsupported operation.");
            }
        }

        if (changes.Select(static change => (change.Type, change.Id)).Distinct().Count() != changes.Count) {
            throw new InvalidDataException("The OSM changeset contains duplicate primitive IDs.");
        }
        return changes;
    }

    private static void AddDeletedPrimitives(IEnumerable<XElement> primitives, ICollection<ChangesetPrimitive> changes) {
        var deletedPrimitives = primitives.ToList();
        if (deletedPrimitives.Count == 0) {
            throw new InvalidDataException("The OSM changeset download contains an empty delete operation.");
        }
        foreach (var primitive in deletedPrimitives) {
            changes.Add(new ChangesetPrimitive(primitive, RequirePrimitiveType(primitive), ReadId(primitive), primitive, IsDeleteOperation: true));
        }
    }

    private async Task<Dictionary<(OsmRelationMemberType Type, long Id), XElement?>> DownloadDeletedPrimitiveHistoryAsync(
        string apiBaseUrl,
        IReadOnlyCollection<ChangesetPrimitive> changes,
        CancellationToken ct) {
        var deletedChanges = changes.Where(static change => change.IsDeleteOperation).ToList();
        if (deletedChanges.Count == 0) return [];

        using var semaphore = new SemaphoreSlim(MaximumConcurrentHistoryRequests);
        var historyResults = await Task.WhenAll(deletedChanges.Select(async change => {
            await semaphore.WaitAsync(ct);
            try {
                var history = await api.DownloadPrimitiveHistoryAsync(apiBaseUrl, change.Type, change.Id, ct);
                return (Key: (change.Type, change.Id), Primitive: ParseLatestHistoryPrimitive(history, change.Type, change.Id));
            } finally {
                semaphore.Release();
            }
        }));
        return historyResults.ToDictionary(static result => result.Key, static result => result.Primitive);
    }

    private static void AddPairedChanges(XElement operation, ICollection<ChangesetPrimitive> changes, bool isDeleteOperation) {
        var oldPrimitives = operation.Element("old")?.Elements().ToDictionary(
            element => (RequirePrimitiveType(element), ReadId(element)));
        var newPrimitives = operation.Element("new")?.Elements().ToList();
        if (oldPrimitives is null || newPrimitives is null || newPrimitives.Count == 0) {
            throw new InvalidDataException("The OSM changeset download is missing old/new primitive data.");
        }
        foreach (var newPrimitive in newPrimitives) {
            var key = (RequirePrimitiveType(newPrimitive), ReadId(newPrimitive));
            if (!oldPrimitives.Remove(key, out var oldPrimitive)) {
                throw new InvalidDataException("The OSM changeset download contains an unmatched primitive version.");
            }
            changes.Add(new ChangesetPrimitive(oldPrimitive, key.Item1, key.Item2, newPrimitive, isDeleteOperation));
        }
        if (oldPrimitives.Count != 0) {
            throw new InvalidDataException("The OSM changeset download contains unmatched old primitives.");
        }
    }

    private static Dictionary<(OsmRelationMemberType Type, long Id), XElement> ParsePrimitives(string xml) {
        var root = ParseXml(xml).Root;
        if (root?.Name.LocalName != "osm") throw new InvalidDataException("The OSM primitive response has an unexpected document format.");
        return root.Elements()
            .Where(static element => IsPrimitiveName(element.Name.LocalName))
            .ToDictionary(element => (RequirePrimitiveType(element), ReadId(element)));
    }

    private static XElement? ParseLatestHistoryPrimitive(string xml, OsmRelationMemberType expectedType, long expectedId) {
        var root = ParseXml(xml).Root;
        if (root?.Name.LocalName != "osm") throw new InvalidDataException("The OSM history response has an unexpected document format.");
        return root.Elements()
            .Where(element => RequirePrimitiveType(element) == expectedType && ReadId(element) == expectedId)
            .OrderByDescending(ReadVersion)
            .FirstOrDefault();
    }

    private static XDocument ParseXml(string xml) {
        using var reader = System.Xml.XmlReader.Create(
            new StringReader(xml),
            new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    private static string BuildChangeXml(IReadOnlyCollection<RevertCandidate> candidates) {
        var root = new XElement("osmChange", new XAttribute("version", "0.6"));
        var modifications = candidates
            .Where(static candidate => !candidate.IsDelete)
            .OrderBy(static candidate => PrimitiveOrder(candidate.Change.Type))
            .Select(static candidate => BuildPrimitive(candidate.Change.OldPrimitive!, candidate.Change.Id, candidate.ExpectedVersion, undelete: candidate.Change.IsDeleteOperation))
            .ToList();
        if (modifications.Count > 0) root.Add(new XElement("modify", modifications));

        var deletions = candidates
            .Where(static candidate => candidate.IsDelete)
            .OrderByDescending(static candidate => PrimitiveOrder(candidate.Change.Type))
            .Select(static candidate => new XElement(
                GetPrimitiveName(candidate.Change.Type),
                new XAttribute("id", candidate.Change.Id.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("version", candidate.ExpectedVersion.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("changeset", "0")))
            .ToList();
        if (deletions.Count > 0) root.Add(new XElement("delete", deletions));
        return new XDocument(root).ToString(SaveOptions.DisableFormatting);
    }

    private static XElement BuildPrimitive(XElement source, long id, int version, bool undelete) {
        var primitive = new XElement(source);
        var allowedAttributes = primitive.Name.LocalName == "node"
            ? new HashSet<string>(["id", "version", "lat", "lon", "visible"], StringComparer.Ordinal)
            : new HashSet<string>(["id", "version", "visible"], StringComparer.Ordinal);
        foreach (var attribute in primitive.Attributes().ToList()) {
            if (!allowedAttributes.Contains(attribute.Name.LocalName)) attribute.Remove();
        }
        primitive.SetAttributeValue("id", id.ToString(CultureInfo.InvariantCulture));
        primitive.SetAttributeValue("version", version.ToString(CultureInfo.InvariantCulture));
        primitive.SetAttributeValue("changeset", "0");
        if (undelete) primitive.SetAttributeValue("visible", "true");
        else primitive.Attribute("visible")?.Remove();
        if (primitive.Name.LocalName == "node" && (primitive.Attribute("lat") is null || primitive.Attribute("lon") is null)) {
            throw new InvalidDataException("A node in the revert is missing its coordinates.");
        }
        return primitive;
    }

    private static string SetChangesetId(string xml, long changesetId) {
        var document = ParseXml(xml);
        foreach (var primitive in document.Descendants().Where(element => IsPrimitiveName(element.Name.LocalName))) {
            primitive.SetAttributeValue("changeset", changesetId.ToString(CultureInfo.InvariantCulture));
        }
        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static void ValidateDiffResult(string response, OsmRevertPlan plan) {
        var root = ParseXml(response).Root;
        if (root?.Name.LocalName != "diffResult") throw new InvalidDataException("OSM accepted the revert upload but returned an invalid diff result.");
        var returned = root.Elements()
            .Where(static element => IsPrimitiveName(element.Name.LocalName))
            .Select(element => (RequirePrimitiveType(element),
                long.TryParse(element.Attribute("old_id")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0))
            .ToHashSet();
        var missing = plan.Items
            .Where(static item => item.IsReady)
            .Where(item => !returned.Contains((item.Type, item.Id)))
            .ToList();
        if (missing.Count > 0) {
            throw new InvalidDataException("OSM accepted the revert upload but its diff result did not report every planned object. Check the new changeset before retrying.");
        }
    }

    private static OsmRelationMemberType RequirePrimitiveType(XElement element) {
        return element.Name.LocalName switch {
            "node" => OsmRelationMemberType.Node,
            "way" => OsmRelationMemberType.Way,
            "relation" => OsmRelationMemberType.Relation,
            _ => throw new InvalidDataException("The OSM response contains an unsupported primitive type.")
        };
    }

    private static long ReadId(XElement element) {
        if (!long.TryParse(element.Attribute("id")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0) {
            throw new InvalidDataException("The OSM response contains an invalid primitive ID.");
        }
        return id;
    }

    private static int ReadVersion(XElement element) {
        if (!int.TryParse(element.Attribute("version")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) || version <= 0) {
            throw new InvalidDataException("The OSM response contains an invalid primitive version.");
        }
        return version;
    }

    private static bool IsExplicitlyInvisible(XElement primitive) {
        return string.Equals(primitive.Attribute("visible")?.Value, "false", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPrimitiveName(string name) => PrimitiveNames.Contains(name, StringComparer.Ordinal);

    private static string GetPrimitiveName(OsmRelationMemberType type) => type switch {
        OsmRelationMemberType.Node => "node",
        OsmRelationMemberType.Way => "way",
        OsmRelationMemberType.Relation => "relation",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static int PrimitiveOrder(OsmRelationMemberType type) => type switch {
        OsmRelationMemberType.Node => 0,
        OsmRelationMemberType.Way => 1,
        OsmRelationMemberType.Relation => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static string GetActionKey(ChangesetPrimitive change) {
        return change.OldPrimitive is null
            ? "Osm.Revert.Action.Delete"
            : change.IsDeleteOperation
                ? "Osm.Revert.Action.Restore"
                : "Osm.Revert.Action.Modify";
    }

    private sealed record ChangesetPrimitive(
        XElement? OldPrimitive,
        OsmRelationMemberType Type,
        long Id,
        XElement NewPrimitive,
        bool IsDeleteOperation);

    private sealed record RevertCandidate(ChangesetPrimitive Change, bool IsDelete, int ExpectedVersion);
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TutorObservations.Web.Data.Audit;

// Turns the small object a caller passes as details into JSON, leaving out anything that must
// never be stored: secrets of any kind, and the written feedback of an observation form (the
// same rule as the CSV export). Checked at every level, so a nested object cannot slip one in.
public static class AuditDetails
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Any property whose name contains one of these.
    private static readonly string[] SecretParts = ["password", "token", "secret", "resetlink", "recoverycode", "authenticator"];

    // The feedback fields of ObservationForm, by exact name.
    private static readonly HashSet<string> FeedbackFields = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(ObservationForm.DidWell), nameof(ObservationForm.CouldImprove), nameof(ObservationForm.Goal),
        nameof(ObservationForm.ActionStep1), nameof(ObservationForm.ActionStep2), nameof(ObservationForm.Summary),
    };

    public static bool IsForbidden(string propertyName)
    {
        var lower = propertyName.ToLowerInvariant();
        return FeedbackFields.Contains(propertyName) || SecretParts.Any(lower.Contains);
    }

    // The fields that changed, as { "Field": { "From": old, "To": new } }. Null when nothing did.
    public static Dictionary<string, object?>? Changes(params (string Field, object? From, object? To)[] fields)
    {
        var changed = fields
            .Where(f => !Equals(f.From, f.To))
            .ToDictionary(f => f.Field, f => (object?)new { f.From, f.To });
        return changed.Count == 0 ? null : changed;
    }

    // Stored details as lines for the Activity page: "Status: New → PA" for a change, "Rows: 4" for
    // a value. Anything that is not the expected JSON object is shown as it is, in one line.
    public static IReadOnlyList<(string Field, string Text)> Describe(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return [("Details", json)];
        }
        if (root is not JsonObject obj)
        {
            return [("Details", json)];
        }

        return obj.Select(p => (p.Key, Text(p.Value))).ToList();

        static string Text(JsonNode? node) => node switch
        {
            null => "(none)",
            JsonObject change when change.Count > 0 && change.All(c => c.Key is "From" or "To") =>
                $"{Text(change["From"])} → {Text(change["To"])}",
            JsonValue value when value.TryGetValue<string>(out var s) => s,
            JsonValue value => value.ToJsonString(),
            _ => node.ToJsonString(Options),
        };
    }

    // Null when there is nothing left to store.
    public static string? Serialize(object? details)
    {
        if (details is null)
        {
            return null;
        }
        if (JsonSerializer.SerializeToNode(details, details.GetType(), Options) is not JsonObject root)
        {
            return null;
        }

        Strip(root);
        return root.Count == 0 ? null : root.ToJsonString(Options);
    }

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).Where(IsForbidden).ToList())
                {
                    obj.Remove(name);
                }
                foreach (var (_, child) in obj)
                {
                    Strip(child);
                }
                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    Strip(child);
                }
                break;
        }
    }
}

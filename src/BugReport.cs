using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>"Signaler un bug" (report.js): the message of the user and what they chose to keep, sent to camra.fr which opens a
/// ticket on Discord (camra-api bugs.js). Linked to the account, unlike the crash reports (Crash.cs).</summary>
public static class BugReport
{
    public static string Os => RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture;

    /// <summary>{ private, url }: private when the account is not on the Discord server, so only the staff sees the ticket.</summary>
    public static async Task<JsonNode?> Send(string message, string image, string journal, CancellationToken ct)
    {
        var body = new JsonObject { ["message"] = message, ["version"] = Bridge.Version, ["os"] = Os };
        if (image != "") body["image"] = image;
        if (journal != "") body["journal"] = journal;
        return await SiteClient.Bug(body, ct);
    }
}

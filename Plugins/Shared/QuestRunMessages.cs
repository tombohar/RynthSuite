// ============================================================================
//  RynthSuite - Plugins/Shared/QuestRunMessages.cs
//  A quest run's messages (2026-12-02) between RynthOracle's Guide tab and
//  RynthQuest, which runs a guide quest's walkthrough. They go through the
//  engine's plugin-command broker (Host.SendPluginCommand), whose strings are
//  ANSI: every value here is JSON written with Utf8JsonWriter's default
//  encoder, which escapes anything outside ASCII, so names keep their letters.
//
//  RynthOracle -> RynthQuest ("RynthQuest", action, value):
//    run     QuestRunRequest: the quest, the step to start from, the player's
//            society, the quest's stamps the character holds, hand-in or not
//    stamps  QuestRunStamps: the quest's stamps held now (while a run is on)
//    step    "N": the run goes to its step N (0-based), done or not
//    stop    "": the run ends
//    show    "": RynthQuest's window opens
//    state   "": RynthQuest answers with "questrun"
//  RynthQuest -> RynthOracle ("RynthOracle", action, value):
//    questrun  QuestRunState: the run's state, sent whenever it changes
//    guide     a quest's title (or ""): Oracle opens its Guide tab on it
//  Linked source in both plugins, so the two sides can't drift. No reflection
//  serializer (NativeAOT plugins): Utf8JsonWriter out, JsonDocument in.
//  The run itself follows SilentKelpie's (Forgejo rynth PR #12); re-implemented.
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RynthCore.Plugin.Shared;

/// <summary>The broker's names for a quest run.</summary>
internal static class QuestRunApi
{
    /// <summary>The plugin that runs quests.</summary>
    public const string QuestPlugin = "RynthQuest";
    /// <summary>The plugin whose Guide tab starts runs and shows them.</summary>
    public const string OraclePlugin = "RynthOracle";

    public const string ActionRun = "run";
    public const string ActionStamps = "stamps";
    public const string ActionStep = "step";
    public const string ActionStop = "stop";
    public const string ActionShow = "show";
    public const string ActionState = "state";
    /// <summary>RynthQuest's answer and news, to RynthOracle.</summary>
    public const string ActionQuestRun = "questrun";
    /// <summary>RynthQuest's window asks RynthOracle to show a quest (a title, or "") in its Guide tab.</summary>
    public const string ActionGuide = "guide";

    /// <summary>The messages' version ("v"); a reader takes any version and reads the fields it knows.</summary>
    public const int Version = 1;

    /// <summary>True for an action RynthQuest takes.</summary>
    public static bool IsQuestAction(string? action) =>
        action is ActionRun or ActionStamps or ActionStep or ActionStop or ActionShow or ActionState;

    internal static string Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", Version);
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static int Int(JsonElement o, string name, int fallback) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;

    internal static bool Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    internal static List<string> Strs(JsonElement o, string name)
    {
        var list = new List<string>();
        if (!o.TryGetProperty(name, out JsonElement a) || a.ValueKind != JsonValueKind.Array) return list;
        foreach (JsonElement e in a.EnumerateArray())
            if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } s) list.Add(s);
        return list;
    }

    internal static void Arr(Utf8JsonWriter w, string name, List<string> items)
    {
        w.WriteStartArray(name);
        foreach (string s in items) w.WriteStringValue(s);
        w.WriteEndArray();
    }
}

/// <summary>"run": a quest to run, and what the run needs to know of the character.</summary>
internal sealed class QuestRunRequest
{
    public GuideQuest? Quest;
    /// <summary>The step to start from (0-based); -1: the quest's first step not done.</summary>
    public int FromStep = -1;
    /// <summary>The player's society ("Celestial Hand", "Eldrytch Web", "Radiant Blood"); "" none.</summary>
    public string Society = "";
    /// <summary>The quest's stamps the character holds now (as the guide writes them).</summary>
    public List<string> Stamps = new();
    /// <summary>Go and hand in: the run starts at the quest's hand-in step, without its loot.</summary>
    public bool HandIn;

    public string ToJson()
    {
        var guide = new QuestGuide();
        if (Quest != null) guide.Quests.Add(Quest);
        string guideJson = guide.ToJson();
        return QuestRunApi.Write(w =>
        {
            w.WritePropertyName("guide");
            w.WriteRawValue(guideJson);
            w.WriteNumber("from", FromStep);
            w.WriteString("society", Society);
            QuestRunApi.Arr(w, "stamps", Stamps);
            if (HandIn) w.WriteBoolean("handIn", true);
        });
    }

    /// <summary>The request, or null when the text isn't one (no quest in it).</summary>
    public static QuestRunRequest? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("guide", out JsonElement g) || g.ValueKind != JsonValueKind.Object) return null;
            QuestGuide guide = QuestGuide.Parse(g.GetRawText());
            if (guide.Quests.Count == 0) return null;
            return new QuestRunRequest
            {
                Quest = guide.Quests[0],
                FromStep = QuestRunApi.Int(r, "from", -1),
                Society = QuestRunApi.Str(r, "society"),
                Stamps = QuestRunApi.Strs(r, "stamps"),
                HandIn = QuestRunApi.Bool(r, "handIn"),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>"stamps": the running quest's stamps the character holds now (the whole set, not a change).</summary>
internal sealed class QuestRunStamps
{
    public string Title = "";
    public List<string> Stamps = new();

    public string ToJson() => QuestRunApi.Write(w =>
    {
        w.WriteString("title", Title);
        QuestRunApi.Arr(w, "stamps", Stamps);
    });

    public static QuestRunStamps? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            return new QuestRunStamps { Title = QuestRunApi.Str(r, "title"), Stamps = QuestRunApi.Strs(r, "stamps") };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>"questrun": where RynthQuest's run stands.</summary>
internal sealed class QuestRunState
{
    public bool Active;
    public string Title = "";
    /// <summary>The step under way (0-based), -1 none.</summary>
    public int Step = -1;
    public int Steps;
    /// <summary>What the run is doing ("Step 2: going to 28.5S, 90.9W").</summary>
    public string Note = "";

    public string ToJson() => QuestRunApi.Write(w =>
    {
        w.WriteBoolean("active", Active);
        w.WriteString("title", Title);
        w.WriteNumber("step", Step);
        w.WriteNumber("steps", Steps);
        w.WriteString("note", Note);
    });

    public static QuestRunState? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            return new QuestRunState
            {
                Active = QuestRunApi.Bool(r, "active"),
                Title = QuestRunApi.Str(r, "title"),
                Step = QuestRunApi.Int(r, "step", -1),
                Steps = QuestRunApi.Int(r, "steps", 0),
                Note = QuestRunApi.Str(r, "note"),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

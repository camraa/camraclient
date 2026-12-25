using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Multiple-choice questions and the list of tasks (Ask.cs).</summary>
public class AskTests
{
    static JsonNode J(string json) => JsonNode.Parse(json)!;
    static string[] Names(Session s) { var d = new JsonArray(); Ask.AddTools(d, s); return d.Select(x => x!["function"]!["name"]!.ToString()).ToArray(); }
    static JsonNode Call(string tasks) => new JsonObject
    {
        ["role"] = "assistant", ["content"] = "",
        ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "c", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "update_tasks", ["arguments"] = tasks } }),
    };

    const string Two = """{"questions":[{"question":"Quel style ?","options":[{"label":"Sombre","description":"Fond noir"},{"label":"Clair"}]},{"question":"Quelles pages ?","multiple":true,"options":["Accueil","Prix","Contact"]}]}""";

    [Fact]
    public void Tools_depend_on_the_mode_and_on_someone_being_there()
    {
        Assert.Equal(new[] { "ask_user", "update_tasks" }, Names(new Session { Mode = "agent" }));
        Assert.Equal(new[] { "ask_user" }, Names(new Session { Mode = "plan" }));
        Assert.Empty(Names(new Session { Mode = "chat" }));
        Assert.Equal(new[] { "update_tasks" }, Names(new Session { Mode = "agent", AutoApprove = true })); // scheduled task running on its own
    }

    [Fact]
    public void Questions_are_read_whatever_way_the_model_writes_them()
    {
        var q = Ask.Questions(J(Two));
        Assert.Equal(2, q.Count);
        Assert.Equal("Fond noir", (string)q[0]!["options"]![0]!["description"]!);
        Assert.False((bool)q[0]!["multiple"]!);
        Assert.Equal("Prix", (string)q[1]!["options"]![1]!["label"]!);
        Assert.Single(Ask.Questions(J("""{"question":"Seule ?","options":["a","b"]}""")));
        Assert.Single(Ask.Questions(J("""{"questions":"[{\"question\":\"En texte ?\",\"options\":[\"a\"]}]"}""")));
        Assert.Empty(Ask.Questions(J("""{"questions":[{"question":" "}]}""")));
        Assert.Empty(Ask.Questions(J("""{"questions":"pas du json"}""")));
        Assert.Empty(Ask.Questions(J("[]")));
    }

    [Fact]
    public void Answers_name_the_chosen_options_and_ignore_the_rest()
    {
        var q = Ask.Questions(J(Two));
        var (text, asked) = Ask.Answers(q, (JsonArray)J("""[{"choices":[1,0]},{"choices":[2,0,9,-1,"x",0],"text":" et le blog "}]"""));
        Assert.Equal("Sombre", (string)asked[0]!["a"]!); // one choice only
        Assert.Equal("Accueil, Contact, et le blog", (string)asked[1]!["a"]!);
        Assert.Contains("- Quelles pages ? → Accueil, Contact, et le blog", text);

        var (partial, _) = Ask.Answers(q, (JsonArray)J("""[{"text":"bleu"}]"""));
        Assert.Contains("- Quel style ? → bleu", partial);
        Assert.Contains("à toi de choisir", partial);

        foreach (var none in new[] { null, new JsonArray(), (JsonArray)J("[null, 3]") })
        {
            var (skipped, list) = Ask.Answers(q, none);
            Assert.StartsWith("L'utilisateur n'a pas répondu", skipped);
            Assert.Equal(2, list.Count);
        }
    }

    [Fact]
    public void Task_list_is_normalized_and_counted()
    {
        var args = J("""{"tasks":[{"title":"Lire","status":"completed"},{"title":"Écrire","status":"in_progress"},{"title":"Tester","status":"?"},{"title":""}]}""");
        Assert.Equal(new[] { "done", "in_progress", "pending" }, Ask.Tasks(args).Select(t => (string)t!["status"]!));
        Assert.Equal("Liste affichée : 1/3 terminées.", Ask.TasksResult(args));
        Assert.Equal("Liste de tâches retirée.", Ask.TasksResult(J("""{"tasks":[]}""")));
    }

    [Fact]
    public void The_list_is_repeated_to_the_model_only_after_a_checkpoint_hid_it()
    {
        var s = new Session { Mode = "agent", Messages = new JsonArray(Call("""{"tasks":[{"title":"Vieille","status":"done"}]}"""), Call("""{"tasks":[{"title":"Étape neuve","status":"in_progress"}]}"""), new JsonObject { ["role"] = "user", ["content"] = "suite" }) };
        Assert.DoesNotContain("Étape neuve", Ask.Prompt(s));
        s.SummaryUpTo = 2;
        Assert.Contains("- [in_progress] Étape neuve", Ask.Prompt(s));
        Assert.DoesNotContain("Vieille", Ask.Prompt(s));
        s.Mode = "chat";
        Assert.Equal("", Ask.Prompt(s));
    }

    [Fact]
    public void The_users_own_list_replaces_the_agents_and_two_changes_make_one()
    {
        var s = new Session { Mode = "agent" };
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "x" });
        s.Messages.Add(Call("""{"tasks":[{"title":"Ancienne","status":"done"}]}"""));
        Ask.SetTasks(s, (JsonArray)J("""[{"title":"A","status":"pending"}]"""));
        var r = Ask.SetTasks(s, (JsonArray)J("""[{"title":"A","status":"done"},{"title":"B","status":"pending"}]"""));
        Assert.Equal(2, (int)r["index"]!);
        Assert.Equal(4, s.Messages.Count);
        Assert.Equal(["A", "B"], Ask.Latest(s.Messages.ToList(), out _)!.Select(t => t!["title"]!.ToString()));
        Assert.Contains("B", Ask.Prompt(s));
        Assert.All(s.Messages.Skip(2), m => Assert.True(Ask.ByUser(m)));
        Ask.SetTasks(s, new());
        Assert.Empty(Ask.Latest(s.Messages.ToList(), out _)!);
    }
}

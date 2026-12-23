using System.Text.Json.Nodes;
#if WINDOWS
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
#endif

namespace CamraClient.Tests;

/// <summary>Search in the messages, branches, answer kept after a comparison, PDF.</summary>
public class LibraryTests
{
    static JsonObject Msg(string role, string text) => new() { ["role"] = role, ["content"] = text };
    static Session Saved(string title, params JsonObject[] messages)
    {
        var s = Store.Instance.CreateSession("");
        s.Title = title;
        foreach (var m in messages) s.Messages.Add(m);
        Store.Instance.SaveSession(s);
        return s;
    }
    static JsonObject? Found(string q, Session s) => (JsonObject?)((JsonArray)Search.Run(q)["items"]!).FirstOrDefault(x => x!["id"]!.ToString() == s.Id);

    [Fact]
    public void Search_ignores_case_and_accents_and_shows_the_passage()
    {
        Assert.Equal("ete a l'ecole 😀 œ", Search.Fold("Été à l'École 😀 Œ"));
        var s = Saved("Entraînement zebulon", Msg("user", "Et la RÉCUPÉRATION après l'épreuve ?\n\nFichier joint : C:\\x\\plan-zeta.txt\n```\nmotcache\n```\n\n[Skill « fix »]\nmotskill"), Msg("assistant", "Deux jours faciles."));
        var hit = Found("recuperation zébulon", s)!["hits"]![0]!;          // one word in a message, the other in the title
        Assert.Equal(0, hit["index"]!.GetValue<int>());
        Assert.Contains(hit["parts"]!.AsArray(), p => p![0]!.ToString() == "RÉCUPÉRATION" && p[1]!.GetValue<bool>());
        Assert.NotNull(Found("plan-zeta", s));
        Assert.Null(Found("motcache", s));                                  // neither the content of a file nor a skill
        Assert.Null(Found("motskill", s));
        Assert.Null(Found("recuperation introuvable", s));
        s.Messages.Add(Msg("assistant", "Un mot nouveau : quokka."));
        File.SetLastWriteTimeUtc(Path.Combine(Store.Instance.DataDir, "sessions", s.Id + ".json"), DateTime.UtcNow.AddMinutes(-1));
        Store.Instance.SaveSession(s);
        Assert.Equal(2, Found("quokka", s)!["hits"]![0]!["index"]!.GetValue<int>());
    }

    [Fact]
    public void A_branch_keeps_the_start_and_leaves_the_original_alone()
    {
        var call = Msg("assistant", "");
        call["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "c1", ["type"] = "function", ["function"] = new JsonObject { ["name"] = "read_file", ["arguments"] = "{}" } });
        var s = Saved("Mon sujet", Msg("user", "un"), Msg("assistant", "deux"), Msg("user", "trois"), call, new JsonObject { ["role"] = "tool", ["tool_call_id"] = "c1", ["content"] = "x" }, Msg("assistant", "fin"));
        (s.Summary, s.SummaryUpTo) = ("résumé", 3);

        var b = Rewind.Branch(s, 2, true);
        Assert.Equal(("⑂ Mon sujet", s.Id, 2, ""), (b.Title, b.BranchOf, b.Messages.Count, b.Summary));     // the summary covers more than the branch
        b.Messages[0]!["content"] = "changé";
        Assert.Equal("un", s.Messages[0]!["content"]!.ToString());
        Assert.Equal(6, s.Messages.Count);
        Assert.Equal("⑂ Mon sujet", Rewind.Branch(b, 1, false).Title);
        Assert.Equal("résumé", Rewind.Branch(s, 6, false).Summary);
        Assert.Equal("New conversation", Rewind.Branch(s, 0, true).Title);
        Assert.Throws<Exception>(() => Rewind.Branch(s, 1, true));          // not a question
        Assert.Throws<Exception>(() => Rewind.Branch(s, 4, false));         // between a tool call and its result
        Assert.Throws<Exception>(() => Rewind.Branch(s, 7, false));
    }

    [Fact]
    public void The_answer_kept_after_a_comparison_becomes_a_conversation()
    {
        var s = Compare.Keep("camra-arion", "Quel temps ?", "Beau.", 12, 3, "");
        Assert.Equal(("Quel temps ?", "camra-arion", 2), (s.Title, s.Model, s.Messages.Count));
        Assert.Equal(3, s.Messages[1]!["usage"]!["completion"]!.GetValue<long>());
        Assert.Throws<Exception>(() => Compare.Keep("camra-gpt", "Quel temps ?", " ", 0, 0, ""));
    }

#if WINDOWS
    // A real WebView2 (installed on Windows 11 and on the CI machines), with a window that is never shown
    [Fact]
    public void A_page_is_saved_as_pdf()
    {
        var path = Path.Combine(TestSetup.DataDir, "essai é.pdf");
        Exception? error = null;
        var thread = new Thread(() =>
        {
            using var form = new Form();
            var parent = form.Handle;
            form.BeginInvoke(async () =>
            {
                try
                {
                    var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(TestSetup.DataDir, "webview"));
                    await Pdf.Save(env, parent, "<!doctype html><meta charset=utf-8><h1>Essai</h1><img src=\"http://127.0.0.1:9/x.png\">", path);
                }
                catch (Exception ex) { error = ex; }
                finally { Application.ExitThread(); }
            });
            Application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(90)), "too long");
        Assert.True(error == null, error?.ToString());
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path)[..4]));
    }
#endif
}

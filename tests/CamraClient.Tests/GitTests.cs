using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Real git, with a bare repository next to it as the remote.</summary>
public class GitTests
{
    readonly string _root = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "git-" + Guid.NewGuid().ToString("N")[..6])).FullName;
    string Repo => Path.Combine(_root, "projet");
    string Bare => Path.Combine(_root, "distant.git");

    static async Task<string> G(string cwd, params string[] args)
    {
        var (c, o) = await Features.Git(cwd, args);
        Assert.True(c == 0, string.Join(' ', args) + "\n" + o);
        return o.Trim();
    }

    async Task Setup(bool remote = true)
    {
        Directory.CreateDirectory(Repo);
        await G(Repo, "init", "-b", "main");
        await G(Repo, "config", "user.name", "Test");
        await G(Repo, "config", "user.email", "test@example.com");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "un\n");
        await G(Repo, "add", "-A");
        await G(Repo, "commit", "-m", "Premier");
        if (!remote) return;
        await G(_root, "init", "--bare", "-b", "main", Bare);
        await G(Repo, "remote", "add", "origin", Bare);
        await G(Repo, "push", "-u", "origin", "main");
    }

    [Fact]
    public async Task A_commit_leaves_out_new_secrets_and_says_so()
    {
        await Setup(remote: false);
        var sub = Directory.CreateDirectory(Path.Combine(Repo, "serveur")).FullName;
        File.WriteAllText(Path.Combine(Repo, "été.txt"), "x");
        File.WriteAllText(Path.Combine(sub, ".env"), "CLE=1");
        File.WriteAllText(Path.Combine(sub, "app.js"), "1");
        var status = await Features.GitStatus(Repo);
        Assert.Contains(status["files"]!.AsArray(), f => f!["path"]!.ToString() == "été.txt");

        Assert.Contains("serveur/.env", await Features.GitCommit(sub, "Ajout")); // from a folder of the repository too
        var files = await G(Repo, "-c", "core.quotepath=off", "ls-files");
        Assert.Contains("serveur/app.js", files);
        Assert.Contains("été.txt", files);
        Assert.DoesNotContain(".env", files);
        Assert.True(File.Exists(Path.Combine(sub, ".env")));

        var ex = await Assert.ThrowsAsync<Exception>(() => Features.GitCommit(Repo, "Encore"));
        Assert.Contains(".env", ex.Message); // nothing else to commit
    }

    [Fact]
    public async Task The_first_commit_leaves_out_secrets()
    {
        Directory.CreateDirectory(Repo);
        await G(Repo, "init", "-b", "main");
        File.WriteAllText(Path.Combine(Repo, ".env"), "CLE=1");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "1");
        Assert.Equal([".env"], await GitPublish.Stage(Repo));
        Assert.Equal("a.txt", await G(Repo, "ls-files"));
    }

    [Theory]
    [InlineData("https://github.com/camraa/app.git", "github.com", "camraa/app", "github")]
    [InlineData("https://moi:ghp_secret@github.com/camraa/app", "github.com", "camraa/app", "github")]
    [InlineData("git@github.com:camraa/app.git", "github.com", "camraa/app", "github")]
    [InlineData("ssh://git@gitlab.exemple.fr:2222/groupe/sous/app.git", "gitlab.exemple.fr", "groupe/sous/app", "gitlab")]
    public void Remote_addresses(string url, string host, string path, string kind)
    {
        var r = GitPublish.ParseRemote("origin", url)!;
        Assert.Equal((host, path, kind), (r.Host, r.Path, r.Kind));
        Assert.DoesNotContain("secret", r.Web);
    }

    [Theory]
    [InlineData(@"C:\depots\app.git")]
    [InlineData("/srv/app.git")]
    public void A_folder_is_not_a_site(string url) => Assert.Null(GitPublish.ParseRemote("origin", url));

    [Theory]
    [InlineData(".env", true)]
    [InlineData("api/.env.local", true)]
    [InlineData("cle.pem", true)]
    [InlineData("home/id_rsa", true)]
    [InlineData(".env.example", false)]
    [InlineData("src/keyboard.cs", false)]
    [InlineData("environment.ts", false)]
    public void Files_that_look_like_secrets(string path, bool secret) => Assert.Equal(secret, GitPublish.LooksSecret(path));

    [Theory]
    [InlineData("feat/Mode sombre été", "feat/mode-sombre-ete")]
    [InlineData("--force", "force")]
    [InlineData("../..//x..y", "x-y")]
    [InlineData("深色", "camra/modifications")]
    public void Branch_names(string from, string to) => Assert.Equal(to, GitPublish.BranchName(from));

    [Fact]
    public void A_draft_is_read_even_when_the_model_wraps_it_or_ignores_the_format()
    {
        var d = GitPublish.ReadDraft("```json\n{\"branch\":\"feat/x\",\"message\":\"feat: x\",\"title\":\"X\",\"body\":\"Détail\"}\n```");
        Assert.Equal("feat/x", d["branch"]!.ToString());
        Assert.Equal("Détail", d["body"]!.ToString());
        var raw = GitPublish.ReadDraft("fix: corrige le calcul\n\n- arrondi");
        Assert.Equal("fix: corrige le calcul", raw["title"]!.ToString());
        Assert.Contains("- arrondi", raw["message"]!.ToString());
    }

    [Fact]
    public void The_page_to_confirm_is_filled_in()
    {
        var u = GitPublish.NewPage(new("origin", "github.com", "camraa/app"), "main", "feat/x", "Titre & co", "a\nb");
        Assert.StartsWith("https://github.com/camraa/app/compare/main...feat%2Fx?", u);
        Assert.Contains("title=Titre%20%26%20co", u);
        Assert.Contains("body=a%0Ab", u);
    }

    [Fact]
    public async Task Commit_leaves_new_secrets_out_and_on_disk()
    {
        await Setup(false);
        File.WriteAllText(Path.Combine(Repo, "b.txt"), "deux");
        File.WriteAllText(Path.Combine(Repo, ".env"), "CLE=1");
        var info = await GitPublish.Info(Repo);
        Assert.Equal(".env", info["secrets"]![0]!.ToString());
        var r = await GitPublish.Run(Repo, new JsonObject { ["message"] = "Ajout" });
        Assert.True(r["committed"]!.GetValue<bool>());
        Assert.Equal("a.txt\nb.txt", (await G(Repo, "ls-files")).Replace("\r", ""));
        Assert.True(File.Exists(Path.Combine(Repo, ".env")));
        await Assert.ThrowsAsync<Exception>(() => GitPublish.Run(Repo, new JsonObject { ["message"] = "Rien" }));
        await GitPublish.Run(Repo, new JsonObject { ["message"] = "Voulu", ["secrets"] = true });
        Assert.Contains(".env", await G(Repo, "ls-files"));
    }

    [Fact]
    public async Task New_branch_commit_and_push_without_touching_main()
    {
        await Setup();
        var main = await G(Bare, "rev-parse", "main");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "deux\n");
        var r = await GitPublish.Run(Repo, new JsonObject { ["message"] = "feat: deux", ["branch"] = "feat/Deux", ["base"] = "main", ["push"] = true });
        Assert.Equal("feat/deux", r["branch"]!.ToString());
        Assert.True(r["pushed"]!.GetValue<bool>());
        Assert.Equal(await G(Repo, "rev-parse", "HEAD"), await G(Bare, "rev-parse", "feat/deux"));
        Assert.Equal(main, await G(Bare, "rev-parse", "main"));
        var info = await GitPublish.Info(Repo);
        Assert.Equal("main", info["base"]!.ToString());
        Assert.Equal(0, info["ahead"]!.GetValue<int>());
        Assert.Equal(1, info["aheadOfBase"]!.GetValue<int>());
        // the same name again: another branch, never the existing one
        await G(Repo, "switch", "main");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "trois\n");
        r = await GitPublish.Run(Repo, new JsonObject { ["message"] = "feat: trois", ["branch"] = "feat/deux", ["push"] = true });
        Assert.Equal("feat/deux-2", r["branch"]!.ToString());
    }

    [Fact]
    public async Task A_refused_push_says_why_and_forces_nothing()
    {
        await Setup();
        var other = Path.Combine(_root, "autre");
        await G(_root, "clone", Bare, other);
        await G(other, "config", "user.name", "Autre");
        await G(other, "config", "user.email", "autre@example.com");
        File.WriteAllText(Path.Combine(other, "c.txt"), "c");
        await G(other, "add", "-A");
        await G(other, "commit", "-m", "Autre");
        await G(other, "push");
        var there = await G(Bare, "rev-parse", "main");
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "deux\n");
        var ex = await Assert.ThrowsAsync<Exception>(() => GitPublish.Run(Repo, new JsonObject { ["message"] = "deux", ["push"] = true }));
        Assert.StartsWith("Envoi refusé", ex.Message);
        Assert.Equal(there, await G(Bare, "rev-parse", "main"));
    }

    [Fact]
    public async Task No_remote_is_said_before_anything_is_committed()
    {
        await Setup(false);
        File.WriteAllText(Path.Combine(Repo, "a.txt"), "deux\n");
        await Assert.ThrowsAsync<Exception>(() => GitPublish.Run(Repo, new JsonObject { ["message"] = "deux", ["push"] = true }));
        Assert.Equal("1", await G(Repo, "rev-list", "--count", "HEAD"));
    }

    [Fact]
    public async Task Agents_with_a_task_each_work_in_their_own_copy()
    {
        await Setup(false);
        var made = await ParallelAgents.Create(Repo, [("camra-gpt", "Tâche A"), ("camra-gpt", "Tâche B")], true);
        var (a, b) = (made[0].Session, made[1].Session);
        Assert.Equal("Tâche B", made[1].Text);
        Assert.NotEqual(a.Worktree, b.Worktree);
        Assert.Equal(a.ParallelId, b.ParallelId);
        Assert.True(a.ParallelSplit);

        File.WriteAllText(Path.Combine(a.Worktree, "a.txt"), "un\ndeux\n");
        await G(a.Worktree, "commit", "-am", "fait par l'agent");           // committed: still counted
        File.WriteAllText(Path.Combine(a.Worktree, "neuf.txt"), "x\ny\n");
        var st = await ParallelAgents.Status(a.ParallelId, id => id == b.Id);
        Assert.Equal(2, st.Count);
        Assert.Equal(2, st[0]!["files"]!.GetValue<int>());
        Assert.False(st[0]!["running"]!.GetValue<bool>());
        Assert.True(st[1]!["running"]!.GetValue<bool>());
        Assert.Equal(0, st[1]!["files"]!.GetValue<int>());
        Assert.Contains("+deux", await ParallelAgents.Diff(a));
        Assert.Equal("un\n", File.ReadAllText(Path.Combine(Repo, "a.txt")).Replace("\r", ""));

        await Features.WorktreeKeep(a);
        Assert.True(File.Exists(Path.Combine(Repo, "neuf.txt")));
        Assert.True(Directory.Exists(b.Worktree));
    }

    [Fact]
    public async Task One_agent_or_an_empty_task_starts_nothing()
    {
        await Setup(false);
        await Assert.ThrowsAsync<Exception>(() => ParallelAgents.Create(Repo, [("camra-gpt", "seul")], true));
        await Assert.ThrowsAsync<Exception>(() => ParallelAgents.Create(Repo, [("camra-gpt", "a"), ("camra-gpt", " ")], true));
        Assert.Single((await G(Repo, "worktree", "list")).Split('\n'));
    }
}

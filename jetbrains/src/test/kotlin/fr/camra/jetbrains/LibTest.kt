package fr.camra.jetbrains

import com.google.gson.JsonArray
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.net.http.HttpClient
import java.nio.file.Files
import java.nio.file.Path
import kotlin.io.path.createDirectories
import kotlin.io.path.exists
import kotlin.io.path.readText
import kotlin.io.path.writeBytes
import kotlin.io.path.writeText

private val WINDOWS = System.getProperty("os.name").startsWith("Windows")

/** Same cases as vscode/test/lib.test.js. Nothing here needs the IDE. */
class LibTest {
    private val dir: Path = Files.createTempDirectory("camra-jb-").toRealPath()
    private val root = dir.resolve("project").also { it.resolve("src").createDirectories() }
    private val http = HttpClient.newHttpClient()
    private val server = FakeApi { x, _ -> x.answer(500, mapOf("error" to "no answer planned")) }
    private val api = Api({ http }) { server.base + "/v1/" to "k" }

    init {
        root.resolve("src/a.js").writeText("const a = 1;\nconst b = 2;\n")
        root.resolve("latin.txt").writeBytes(byteArrayOf(0x63, 0x61, 0x66, 0xe9.toByte()))
        dir.resolve("secret.txt").writeText("secret")
    }

    @After fun clean() { server.close(); dir.toFile().deleteRecursively() }

    /** Writes on the disk and records the questions. */
    private inner class TestHost(val answer: () -> Boolean = { true }) : Host {
        val asked = mutableListOf<Request>()
        override val roots = listOf(root)
        override suspend fun read(file: Path): String? = null
        override suspend fun approve(request: Request): Boolean { asked += request; return answer() }
        override suspend fun apply(change: EditRequest): String { change.file.parent.createDirectories(); change.file.writeText(change.after); return "" }
        override suspend fun problems(file: Path?) = "src/a.js:1: Error: x"
        fun run(name: String, vararg args: Pair<String, Any?>) = runBlocking { Tools(this@TestHost).execute(name, json(*args)) }
    }

    @Test fun `chat - text cut anywhere, tool call in pieces, key sent, camra-beast capped`() = runBlocking {
        server.reply = { x, _ ->
            x.responseHeaders.add("Content-Type", "text/event-stream")
            x.sendResponseHeaders(200, 0)
            val deltas = listOf(content("é"), mapOf("reasoning_content" to "hm"), content("€!"), toolCall("c1", "read_file", "{\"pa"),
                mapOf("tool_calls" to listOf(mapOf("index" to 0, "function" to mapOf("arguments" to "th\":\"x\"}")))))
            val all = (deltas.joinToString("") { "data: ${GSON.toJson(mapOf("choices" to listOf(mapOf("delta" to it))))}\r\n\r\n" } + "data: [DONE]\n\n").toByteArray()
            for (part in all.toList().chunked(7)) { x.responseBody.write(part.toByteArray()); x.responseBody.flush() }
        }
        val text = StringBuffer(); val thought = StringBuffer()
        val r = api.chat("camra-beast", JsonArray(), effort = "high", onText = { text.append(it) }, onReasoning = { thought.append(it) })
        assertEquals("é€!", text.toString())
        assertEquals("hm", thought.toString())
        assertEquals("é€!", r.content)
        assertEquals(listOf("c1", "read_file", "{\"path\":\"x\"}"), r.toolCalls.single().let { listOf(it.id, it.name, it.args) })
        val q = server.seen.last()
        assertEquals("/v1/chat/completions", q.path)
        assertEquals("Bearer k", q.auth)
        assertEquals(32000, q.body!!["max_tokens"].asInt)
        assertEquals("high", q.body["reasoning_effort"].asString)
    }

    @Test fun `API errors keep their status and message, only Camra models are listed, balance in both forms`() = runBlocking {
        server.reply = { x, _ -> x.answer(429, mapOf("error" to mapOf("message" to "quota"))) }
        val e = catching { api.chat("camra-gpt", JsonArray()) }.exceptionOrNull() as ApiError
        assertEquals(429 to "quota", e.status to e.message)
        server.reply = { x, _ -> x.answer(200, mapOf("data" to listOf("other", "camra-gpt", "camra-arion").map { mapOf("id" to it) })) }
        assertEquals(listOf("camra-gpt", "camra-arion"), api.models())
        server.reply = { x, _ -> x.answer(200, mapOf("name" to "x", "remaining_tokens" to 0, "camraTokens" to mapOf("remaining" to 1234567))) }
        assertEquals(1234567L, api.balance())
        server.reply = { x, _ -> x.answer(200, mapOf("balance" to 5)) }
        assertEquals(5L, api.balance())
    }

    @Test fun `a cancelled answer closes the connection at once`() = runBlocking {
        server.reply = { x, _ -> x.stream(content("a"), end = false); Thread.sleep(8000) }
        val t0 = System.nanoTime()
        try { withTimeout(700) { api.chat("camra-gpt", JsonArray()) }; fail() } catch (_: TimeoutCancellationException) { }
        assertTrue((System.nanoTime() - t0) / 1e9 < 4)
    }

    @Test fun `sign-in - code shown, waits, survives a restart of the site`() = runBlocking {
        var polls = 0
        server.reply = { x, _ ->
            if (x.requestURI.path.endsWith("/start")) x.answer(200, mapOf("code" to "secret", "user_code" to "ABCD-2345", "verify_url" to "https://camra.fr/x", "interval" to 1, "expires_in" to 60))
            else if (++polls == 1) x.answer(502, mapOf<String, String>())
            else x.answer(200, mapOf("status" to "approved", "api_key" to "sk", "user" to mapOf("name" to "n")))
        }
        var shown: Pair<String, String>? = null
        val r = link(http, server.base, "1", "pc") { code, url -> shown = code to url }
        assertEquals("ABCD-2345" to "https://camra.fr/x", shown)
        assertEquals(listOf("approved", "sk", "n"), listOf(r.status, r.apiKey, r.user))
    }

    @Test fun `tools - reading stays in the project, even through a link`() {
        val h = TestHost()
        assertEquals("src/\nlatin.txt", h.run("list_dir"))
        assertEquals("2\tconst b = 2;\n… [3 lines in total]", h.run("read_file", "path" to "src/a.js", "offset" to 2, "limit" to 1))
        for (p in listOf("../secret.txt", dir.resolve("secret.txt").toString(), "\\\\server\\share\\x", "//server/share/x")) {
            val r = h.run("read_file", "path" to p)
            assertTrue(r, r.startsWith("Error: Refused") || r.startsWith("Error: no such file"))
        }
        assertTrue(h.run("read_file", "path" to "nope.txt").startsWith("Error: no such file"))
        try { Files.createSymbolicLink(root.resolve("link"), dir) } catch (_: Exception) { assumeTrue("no links here", false) }
        assertTrue("outside" in h.run("read_file", "path" to "link/secret.txt"))
        assertTrue("outside" in h.run("write_file", "path" to "link/new.txt", "content" to "x"))
        assertEquals("No result.", h.run("search", "pattern" to "secret"))
        assertEquals(0, h.asked.size)
    }

    @Test fun `tools - search, with a filter, and a regex that never ends`() {
        val h = TestHost()
        assertEquals("src/a.js:1: const a = 1;\nsrc/a.js:2: const b = 2;", h.run("search", "pattern" to "const \\w", "glob" to "*.js"))
        assertEquals("src/a.js:2: const b = 2;", h.run("search", "pattern" to "b = ", "glob" to "**/*.js"))
        assertEquals("No result.", h.run("search", "pattern" to "const", "glob" to "*.{ts}"))
        assertTrue(h.run("search", "pattern" to "(").startsWith("Error"))
        root.resolve("slow.txt").writeText("a".repeat(60) + "!")
        val t0 = System.nanoTime()
        assertThrows(CancellationException::class.java) { runBlocking { withTimeout(400) { Tools(h).execute("search", json("pattern" to "^(a|aa)+\\1x$", "glob" to "slow.txt")) } } }
        assertTrue((System.nanoTime() - t0) / 1e9 < 5)
    }

    @Test fun `tools - nothing is written or run without a yes`() {
        val no = TestHost { false }
        assertTrue("refused" in no.run("write_file", "path" to "new.txt", "content" to "x"))
        assertTrue("refused" in no.run("run_command", "command" to "echo x"))
        assertFalse(root.resolve("new.txt").exists())
        assertEquals(2, no.asked.size)

        val yes = TestHost()
        assertTrue(yes.run("write_file", "path" to "deep/new.txt", "content" to "x").startsWith("Created"))
        assertNull((yes.asked[0] as EditRequest).before)
        assertTrue("UTF-8" in yes.run("edit_file", "path" to "latin.txt", "old_string" to "c", "new_string" to "k"))
        val out = yes.run("run_command", "command" to if (WINDOWS) "echo \"salut  é\"" else "printf \"salut  \\303\\251\\n\"")
        assertTrue(out, Regex("salut  é\\s+\\[exit code 0]").containsMatchIn(out))
        assertTrue(yes.run("run_command", "command" to "exit 3").endsWith("[exit code 3]"))

        // typed by the user while the question was on screen
        val file = root.resolve("src/a.js")
        val late = TestHost { file.writeText(file.readText() + "// me\n"); true }
        assertTrue("changed in the meantime" in late.run("edit_file", "path" to "src/a.js", "old_string" to "a = 1", "new_string" to "a = 3"))
        assertTrue("a = 1" in file.readText())
    }

    @Test fun `tools - a command that lasts is stopped with what it started`() {
        val wait = if (WINDOWS) "ping -n 60 127.0.0.1" else "sleep 60 & sleep 60"
        val t0 = System.nanoTime()
        assertTrue("stopped after 2 s" in TestHost().run("run_command", "command" to wait, "timeout_seconds" to 2))
        assertThrows(CancellationException::class.java) { runBlocking { withTimeout(1000) { Tools(TestHost()).execute("run_command", json("command" to wait)) } } }
        assertTrue((System.nanoTime() - t0) / 1e9 < 20)
    }

    @Test fun `files that run by themselves are always asked`() {
        for (f in listOf("/p/.idea/workspace.xml", "/p/.git/hooks/pre-commit", "/p/.husky/a", "/p/build.gradle.kts", "/p/x.iml", "/p/.GIT./config", "/p/a.run.xml")) assertTrue(f, isSensitive(Path.of(f)))
        for (f in listOf("/p/src/git.js", "/p/.gitignore", "/p/idea/a.js")) assertFalse(f, isSensitive(Path.of(f)))
    }

    @Test fun `edit_file - exact and unique, dollar is plain text`() {
        assertEquals("a $& $1", replaceOnce("a b", "b", "$& $1"))
        assertEquals("un\n2\n", replaceOnce("un\ndeux\n", "un\r\ndeux", "un\r\n2"))
        for (t in listOf("a a" to "a", "aaa" to "aa", "a" to "z")) assertThrows(IllegalArgumentException::class.java) { replaceOnce(t.first, t.second, "b") }
    }

    @Test fun `agent - calls a tool, gives its result back, answers`() = runBlocking {
        var n = 0
        server.reply = { x, _ -> if (n++ == 0) x.stream(content("Je lis."), toolCall("c1", "read_file", mapOf("path" to "src/a.js")), toolCall("c2", "nope", "{", 1)) else x.stream(content("Fini.")) }
        val conv = Conversation(messages = mutableListOf(Message("user", "go")))
        val run = mutableListOf<String>()
        turn(api, conv, "camra-gpt", "S", Tools(TestHost()), "", object : TurnEvents { override fun tool(id: String) { run += id } })
        assertEquals(listOf("c1", "c2"), run)
        assertEquals(listOf("user", "assistant", "tool", "tool", "assistant"), conv.messages.map { it.role })
        val sent = server.seen.last().body!!
        val messages = sent.getAsJsonArray("messages").map { it.asJsonObject }
        assertEquals(listOf("system", "user", "assistant", "tool", "tool"), messages.map { it["role"].asString })
        assertTrue("const b" in messages[3]["content"].asString)
        assertTrue("invalid JSON" in messages[4]["content"].asString)
        assertTrue(sent.getAsJsonArray("tools").size() > 3)
    }

    @Test fun `a stopped tool call is not sent again, a long conversation fits`() {
        fun calls(id: String) = Message("assistant", tool_calls = listOf(Call(id, function = Function("x", "{}"))))
        assertEquals(listOf(Message("user", "a")), toApi(listOf(Message("user", "a", display = "z"), calls("1"), Message("assistant", error = "Stopped"))))
        val long = mutableListOf(Message("user", "old" + "x".repeat(500)), Message("assistant", "y"), Message("user", "new"))
        for (i in 0 until 9) { long += calls("$i"); long += Message("tool", "z".repeat(1000), tool_call_id = "$i") }
        val one = fit(long, 8000)
        assertEquals(long.size, one.size)
        assertTrue(one[4].content.startsWith("[old result"))
        assertEquals("the stored conversation is not changed", 1000, long[4].content.length)
        assertEquals("new", fit(long, 7000)[0].content)
    }

    @Test fun `onlyCode removes the fence, keeps the indentation`() {
        assertEquals("  a();", onlyCode("```js\n  a();\n```\n"))
        assertEquals("  a();", onlyCode("\n  a();\n"))
        assertEquals("x = `\n```\n`", onlyCode("x = `\n```\n`"))
    }

    @Test fun `every text is translated in the 7 other languages, with the same holes`() {
        val source = Path.of("src/main/kotlin/fr/camra/jetbrains")
        val code = Files.list(source).use { s -> s.toList() }.joinToString("\n") { it.readText() }
        val used = Regex("""(?:\bT|CamraAction|CodeAction|CamraIntention)\("((?:[^"\\]|\\.)*)"""").findAll(code).map { it.groupValues[1].replace("\\\"", "\"") }.toMutableSet()
        used += Regex("""NO_JCEF = "((?:[^"\\]|\\.)*)"""").find(code)!!.groupValues[1].replace("\\\"", "\"")
        assertTrue(used.size > 60)
        fun holes(s: String) = Regex("""\{\d}""").findAll(s).map { it.value }.sorted().toList()
        for (language in L10n.LANGUAGES.keys - "en") for (text in used) {
            val translated = L10n.of(language)[text] ?: throw AssertionError("$language: $text")
            if (!text.contains(Regex("^(cmd|cfg|effort)\\."))) assertEquals("$language: $text", holes(text), holes(translated))
        }
    }
}

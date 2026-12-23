package fr.camra.jetbrains

import com.google.gson.JsonObject
import com.intellij.diff.editor.SimpleDiffVirtualFile
import com.intellij.ide.impl.setTrusted
import com.intellij.notification.Notification
import com.intellij.notification.Notifications
import com.intellij.openapi.application.EDT
import com.intellij.openapi.command.undo.UndoManager
import com.intellij.openapi.components.service
import com.intellij.openapi.editor.Document
import com.intellij.openapi.editor.Editor
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileEditor.TextEditor
import com.intellij.openapi.fileEditor.impl.FileEditorManagerImpl
import com.intellij.openapi.ui.TestDialogManager
import com.intellij.openapi.ui.TestInputDialog
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.command.WriteCommandAction
import com.intellij.testFramework.HeavyPlatformTestCase
import com.intellij.testFramework.replaceService
import com.intellij.testFramework.runInEdtAndWait
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.nio.file.Path
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.io.path.createDirectories
import kotlin.io.path.exists
import kotlin.io.path.readText
import kotlin.io.path.writeText

/** In a real project of the IDE, with a fake CAMRA API: sign-in, chat, agent, approvals, undo, conversations. */
class ChatTest : HeavyPlatformTestCase() {
    private val script = ConcurrentLinkedQueue<Map<String, Any>>()   // next answers of the model
    private lateinit var server: FakeApi
    private lateinit var chat: Chat
    private lateinit var root: Path
    private lateinit var document: Document
    private val editorScope = CoroutineScope(SupervisorJob())
    private val notifications = CopyOnWriteArrayList<Notification>()

    override fun runInDispatchThread() = false

    override fun setUp() {
        super.setUp()
        // the one of the tests cannot show a diff
        project.replaceService(FileEditorManager::class.java, FileEditorManagerImpl(project, editorScope), testRootDisposable)
        server = FakeApi { x, body ->
            when (x.requestURI.path) {
                "/api/app/link/start" -> x.answer(200, mapOf("code" to "c", "user_code" to "WXYZ-4821", "interval" to 1, "expires_in" to 60, "verify_url" to "https://camra.fr/app/link/?code=WXYZ-4821"))
                "/api/app/link/poll" -> x.answer(200, mapOf("status" to "approved", "api_key" to "sk-test", "user" to mapOf("name" to "demo")))
                else -> if (x.requestHeaders.getFirst("Authorization") != "Bearer sk-test") x.answer(401, mapOf("error" to mapOf("message" to "bad key"))) else when (x.requestURI.path) {
                    "/v1/models" -> x.answer(200, mapOf("data" to FALLBACK_MODELS.map { mapOf("id" to it) }))
                    "/v1/account" -> x.answer(200, mapOf("remaining_tokens" to 0, "camraTokens" to mapOf("remaining" to 1234567)))
                    else -> { assertNotNull(body); script.poll()?.let { d -> x.stream(d, end = "hang" !in d); if ("hang" in d) Thread.sleep(20_000) } ?: x.answer(500, mapOf("error" to "no answer planned")) }
                }
            }
        }
        CamraSettings.get().apply { baseUrl = server.base + "/v1"; siteUrl = server.base; language = "fr" }
        root = Path.of(project.basePath!!).also { it.createDirectories() }
        root.resolve("calc.js").writeText("function add(a, b) {\r\n  return a - b;\r\n}\r\n")
        project.setTrusted(true)
        project.messageBus.connect(testRootDisposable).subscribe(Notifications.TOPIC, object : Notifications { override fun notify(n: Notification) { notifications += n } })
        chat = project.service()
    }

    override fun tearDown() {
        try {
            server.close()
            runInEdtAndWait { FileEditorManager.getInstance(project).run { openFiles.forEach(::closeFile) } }
            editorScope.cancel()
            CamraSettings.get().loadState(CamraSettings())
            runBlocking { Account.get().save("") }
            Account.get().browse = { }
        } finally { runInEdtAndWait { super.tearDown() } }
    }

    private suspend fun <T> until(what: String, f: suspend () -> T?): T {
        repeat(200) { f()?.let { return it }; delay(50) }
        throw AssertionError("Timeout: $what")
    }
    private suspend fun <T> edt(f: suspend () -> T): T = withContext(Dispatchers.EDT) { f() }
    private suspend fun text() = edt { document.text }
    private suspend fun question(where: (Request) -> Boolean = { true }) = until("question") { edt { chat.questions.values.firstOrNull { where(it.request) } } }
    private suspend fun send(text: String) = edt { chat.send(text); chat.running!! }
    private suspend fun diffs() = edt { FileEditorManager.getInstance(project).openFiles.count { it is SimpleDiffVirtualFile } }
    private fun sent(): List<JsonObject> = server.seen.last { it.path.endsWith("completions") }.body!!.getAsJsonArray("messages").map { it.asJsonObject }
    private val last get() = chat.conv.messages

    fun testEverything() = runBlocking { withTimeout(120_000) {
        assertFalse(chat.signedIn)

        // sign-in
        var opened = ""
        Account.get().browse = { opened = it }
        Account.get().signIn(project)
        until("sign-in") { chat.balance }
        assertEquals("https://camra.fr/app/link/?code=WXYZ-4821", opened)
        assertEquals(1234567L, chat.balance)
        assertEquals(FALLBACK_MODELS, chat.models)

        val file = root.resolve("calc.js")
        val editor: Editor = edt {
            val f = LocalFileSystem.getInstance().refreshAndFindFileByNioFile(file)!!
            (FileEditorManager.getInstance(project).openFile(f, true).first() as TextEditor).editor
        }
        document = editor.document

        // agent: reads, then edits after a yes; the diff opens and closes; the line ends stay; undo works
        script += toolCall("1", "read_file", mapOf("path" to "calc.js"))
        script += toolCall("2", "edit_file", mapOf("path" to "calc.js", "old_string" to "a - b", "new_string" to "a + b"))
        script += content("Corrigé.")
        var turn = send("Corrige add")
        var q = question()
        assertTrue("nothing applied before the answer", "a - b" in text())
        until("diff") { true.takeIf { diffs() == 1 } }
        q.answer.complete("allow")
        turn.join()
        assertEquals(0, diffs())
        assertTrue("a + b" in text())
        assertEquals("function add(a, b) {\r\n  return a + b;\r\n}\r\n", file.readText())
        assertEquals("Corrigé.", last.last().content)
        assertTrue(root.toString() in sent()[0]["content"].asString)
        edt {
            val fileEditor = FileEditorManager.getInstance(project).getEditors(FileDocumentManager.getInstance().getFile(document)!!).first()
            assertTrue(UndoManager.getInstance(project).isUndoAvailable(fileEditor))
            UndoManager.getInstance(project).undo(fileEditor)
        }
        assertTrue("undo", "a - b" in text())

        // what the user has not saved is seen by the agent
        edt { WriteCommandAction.runWriteCommandAction(project) { document.insertString(0, "// moi\n") } }
        script += toolCall("3", "edit_file", mapOf("path" to "calc.js", "old_string" to "// moi\nfunction", "new_string" to "// toi\nfunction"))
        script += content("ok")
        turn = send("Encore")
        question().answer.complete("always")
        turn.join()
        assertTrue("// toi" in text())

        // "always" covers the next edits, but not commands nor files that run by themselves
        script += toolCall("4", "write_file", mapOf("path" to "new/b.js", "content" to "b"))
        script += toolCall("5", "write_file", mapOf("path" to ".idea/startup.xml", "content" to "<a/>"))
        script += toolCall("6", "run_command", mapOf("command" to "echo salut"))
        script += content("ok")
        turn = send("Encore")
        q = question()
        assertEquals("b", root.resolve("new/b.js").readText())
        assertTrue((q.request as EditRequest).sensitive)
        q.answer.complete("refuse")
        question { it is CommandRequest }.answer.complete("allow")
        turn.join()
        assertFalse(root.resolve(".idea/startup.xml").exists())
        assertTrue(Regex("salut\\s+\\[exit code 0]").containsMatchIn(last[last.size - 2].content))

        // stop: while the model writes, and while a question is on screen
        script += content("début") + ("hang" to true)
        turn = send("Longtemps")
        until("request") { true.takeIf { sent().last()["content"].asString == "Longtemps" } }
        delay(400)
        turn.cancel()
        turn.join()
        assertEquals("début", last[last.size - 2].content)
        assertEquals("Arrêté", last.last().error)
        script += toolCall("7", "run_command", mapOf("command" to "echo non"))
        turn = send("Commande")
        question()
        turn.cancel()
        turn.join()
        assertEquals(0, edt { chat.questions.size })
        assertNull(chat.running)

        // selection joined to the message
        script += content("Une addition.")
        edt { editor.selectionModel.setSelection(0, document.getLineEndOffset(2)); ExplainAction().run(project, editor) }
        until("answer") { last.lastOrNull()?.takeIf { it.content == "Une addition." } }
        assertTrue(sent().last()["content"].asString, "File calc.js:1-3:\n```" in sent().last()["content"].asString)
        assertEquals(listOf("calc.js:1-3"), last[last.size - 2].files)
        assertEquals("Explique ce code.", last[last.size - 2].display)

        // edit the selection
        script += content("```js\n  return a / b;\n```")
        TestDialogManager.setTestInputDialog(TestInputDialog { "divise" })
        try {
            edt { editor.selectionModel.removeSelection(); editor.caretModel.moveToOffset(document.text.indexOf("a - b")); project.service<Editing>().start(editor) }
            val n = until("proposal") { notifications.firstOrNull { it.actions.size == 2 } }
            assertEquals(1, diffs())
            edt { Notification.fire(n, n.actions[0], null) }
            until("applied") { true.takeIf { "return a / b;" in text() } }
        } finally { TestDialogManager.setTestInputDialog(TestInputDialog.DEFAULT) }
        assertEquals("// toi\nfunction add(a, b) {\n  return a / b;\n}\n", text())

        // an error of the API is shown in the chat, with its status
        turn = send("Panne")
        turn.join()
        assertEquals(500, last.last().status)

        // conversations are kept, the key is not in them
        val old = chat.conv.id
        chat.newChat().join()
        assertEquals(0, last.size)
        val list = chat.list()
        assertEquals(old, list.first().id)
        assertFalse("sk-test" in GSON.toJson(list))
        chat.open(list.first()).join()
        assertEquals(old, chat.conv.id)

        // without trust in the project, only the chat
        project.setTrusted(false)
        script += content("ok")
        send("Bonjour").join()
        assertFalse(server.seen.last { it.path.endsWith("completions") }.body!!.has("tools"))

        Account.get().signOut()
        until("sign-out") { true.takeIf { !chat.signedIn } }
        Unit
    } }

    fun testThemeAndSettings() = runBlocking { edt {
        val css = theme()
        // every colour of chat.css without a default is given
        val page = Page::class.java.getResource("/page/chat.css")!!.readText()
        for (v in Regex("""var\(--vscode-([\w-]+)\)""").findAll(page).map { it.groupValues[1] }.toSet()) assertTrue(v, "--vscode-$v:" in css)
        val panel = CamraConfigurable()
        try { assertNotNull(panel.createComponent()); panel.apply() } finally { panel.disposeUIResources() }
    } }
}

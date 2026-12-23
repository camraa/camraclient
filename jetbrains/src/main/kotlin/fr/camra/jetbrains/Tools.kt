package fr.camra.jetbrains

import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.intellij.execution.configurations.GeneralCommandLine
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withContext
import java.io.IOException
import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.file.FileVisitResult
import java.nio.file.Files
import java.nio.file.LinkOption
import java.nio.file.NoSuchFileException
import java.nio.file.Path
import java.nio.file.SimpleFileVisitor
import java.nio.file.attribute.BasicFileAttributes
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlin.coroutines.CoroutineContext
import kotlin.coroutines.cancellation.CancellationException
import kotlin.coroutines.coroutineContext
import kotlin.io.path.isDirectory
import kotlin.io.path.name

// The agent's tools. Reading is free, limited to the folders of the project; every write or command goes through
// Host.approve() first. Same tools as vscode/lib/tools.js.

private const val MAX_RESULT = 30_000
private const val MAX_FILE = 5_000_000L
private const val MAX_HITS = 300
private const val SEARCH_SECONDS = 20
private const val REFUSED = "The user refused this action. Ask how to continue, or suggest something else."
private val SKIP = setOf(".git", ".gradle", ".idea", "node_modules", "bin", "obj", ".venv", "dist", "build", "out", "target")

/** Text with \n line ends, like the documents of the IDE; [readOnly] when it is not UTF-8 (writing it back would damage it). */
class FileText(val text: String, val readOnly: Boolean = false)

sealed interface Request
class CommandRequest(val command: String) : Request
/** [before] is null for a new file. */
class EditRequest(val file: Path, val before: String?, val after: String, val sensitive: Boolean) : Request

/** What the tools need from the IDE. */
interface Host {
    val roots: List<Path>
    /** Unsaved text of a file open in the editor, or null. */
    suspend fun read(file: Path): String?
    suspend fun approve(request: Request): Boolean
    /** Writes the change; returns a remark for the model, or "". */
    suspend fun apply(change: EditRequest): String
    suspend fun problems(file: Path?): String
    /** Around a command: save the documents before, see the changed files after. */
    suspend fun beforeCommand() {}
    suspend fun afterCommand() {}
}

class Tools(private val host: Host) {
    /** Runs one tool call and returns the text given to the model. Only a cancellation throws. */
    suspend fun execute(name: String, args: JsonObject?): String {
        if (args == null) return "Error: invalid JSON arguments."
        return try { withContext(Dispatchers.IO) { run(name, Args(args)) } }
        catch (e: CancellationException) { throw e }
        catch (e: NoSuchFileException) { "Error: no such file: ${e.file}" }
        catch (e: Exception) { "Error: ${e.message ?: e.javaClass.simpleName}" }
    }

    private class Args(val o: JsonObject) {
        fun text(name: String): String = o[name]?.takeIf { it.isJsonPrimitive }?.asString.orEmpty()
        fun int(name: String, default: Int): Int = text(name).toDoubleOrNull()?.toInt() ?: default
    }

    private suspend fun run(name: String, args: Args): String = when (name) {
        "run_command" -> command(args)
        "get_problems" -> trunc(host.problems(if (args.text("path").isBlank()) null else resolve(host.roots, args.text("path"))).ifEmpty { "No problem." })
        "list_dir" -> {
            val dir = resolve(host.roots, args.text("path"))
            val rows = Files.list(dir).use { s -> s.map { it.name + if (it.isDirectory()) "/" else "" }.toList() }
            trunc(rows.sortedWith(compareBy<String> { !it.endsWith("/") }.thenBy(String.CASE_INSENSITIVE_ORDER) { it }).joinToString("\n").ifEmpty { "(empty folder)" })
        }
        "search" -> trunc(search(resolve(host.roots, args.text("path")), args.text("pattern"), args.text("glob")))
        "read_file" -> readFile(args)
        "write_file", "edit_file" -> edit(name == "write_file", args)
        else -> "Error: unknown tool \"$name\"."
    }

    private suspend fun read(file: Path): FileText = host.read(file)?.let { FileText(it) } ?: readDisk(file)

    private suspend fun readFile(args: Args): String {
        val lines = read(resolve(host.roots, args.text("path"))).text.split("\n")
        val from = args.int("offset", 1).coerceAtLeast(1)
        val part = lines.drop(from - 1).take(args.int("limit", 2000).coerceAtLeast(1))
        if (part.isEmpty()) return "(nothing after line ${lines.size})"
        val more = if (from - 1 + part.size < lines.size) "\n… [${lines.size} lines in total]" else ""
        return trunc(part.withIndex().joinToString("\n") { (i, l) -> "${from + i}\t$l" }) + more
    }

    private suspend fun edit(whole: Boolean, args: Args): String {
        val file = resolve(host.roots, args.text("path"))
        val current = try { read(file) } catch (e: NoSuchFileException) { if (whole) null else throw e }
        if (current?.readOnly == true) return "Error: this file is not in UTF-8. Nothing was changed: the user can convert it to UTF-8 in the IDE."
        val before = current?.text
        val after = when {
            !whole -> replaceOnce(before!!, args.text("old_string"), args.text("new_string"))
            before == null -> args.text("content")
            else -> lf(args.text("content"))
        }
        if (before == after) return "Nothing to change: the file already has this content."
        val change = EditRequest(file, before, after, isSensitive(real(file)))
        if (!host.approve(change)) return REFUSED
        coroutineContext.ensureActive()
        // the user may have typed in the file while the question was on screen
        val now = try { read(file).text } catch (_: IOException) { null }
        if (now != before) return "Error: the file changed in the meantime. Read it again before editing it."
        return host.apply(change).ifEmpty { "${if (before == null) "Created" else "Edited"}: $file" }
    }

    private suspend fun command(args: Args): String {
        val command = args.text("command")
        if (command.isBlank()) return "Error: empty command."
        if (!host.approve(CommandRequest(command))) return REFUSED
        coroutineContext.ensureActive()
        host.beforeCommand()
        return try { exec(command, host.roots.first(), args.int("timeout_seconds", 120).coerceIn(1, 600)) } finally { host.afterCommand() }
    }

    companion object {
        private fun fn(name: String, description: String, required: List<String>, vararg properties: Triple<String, String, String>) = mapOf(
            "type" to "function",
            "function" to mapOf(
                "name" to name, "description" to description,
                "parameters" to mapOf("type" to "object", "properties" to properties.associate { (n, type, d) -> n to mapOf("type" to type, "description" to d) }, "required" to required),
            ),
        )

        private fun string(name: String, description: String) = Triple(name, "string", description)
        private fun integer(name: String, description: String) = Triple(name, "integer", description)

        val DEFINITIONS: JsonArray = GSON.toJsonTree(listOf(
            fn("list_dir", "List files and folders in a directory (relative to the project folder).", listOf(), string("path", "Directory path. Default: project folder.")),
            fn("read_file", "Read a text file. Returns numbered lines.", listOf("path"),
                string("path", "File path"), integer("offset", "First line (1-based)"), integer("limit", "Max lines (default 2000)")),
            fn("search", "Search file contents with a Java regular expression (recursive, line by line).", listOf("pattern"),
                string("pattern", "Regex"), string("path", "Directory to search (default project folder)"), string("glob", "File name filter, e.g. *.kt")),
            fn("get_problems", "Errors and warnings the IDE shows (compiler, inspections) for one file, or for all the files open in the editor.", listOf(),
                string("path", "File path. Default: the open files.")),
            fn("write_file", "Create or overwrite a file with the given content.", listOf("path", "content"), string("path", "File path"), string("content", "Full file content")),
            fn("edit_file", "Replace an exact, unique string in a file.", listOf("path", "old_string", "new_string"),
                string("path", "File path"), string("old_string", "Exact text to replace (must be unique)"), string("new_string", "Replacement text")),
            fn("run_command", "Run a command in the project folder and return its output (PowerShell on Windows, sh elsewhere).", listOf("command"),
                string("command", "Command"), integer("timeout_seconds", "Timeout (default 120, max 600)")),
        )).asJsonArray

        /** Short text shown to the user for a tool call. */
        fun describe(name: String, args: JsonObject?): String {
            fun arg(key: String) = args?.get(key)?.takeIf { it.isJsonPrimitive }?.asString.orEmpty()
            return when (name) { "run_command" -> arg("command"); "search" -> arg("pattern"); else -> arg("path").ifEmpty { "." } }
        }
    }
}

private fun trunc(s: String) = if (s.length <= MAX_RESULT) s else s.take(MAX_RESULT) + "\n… [truncated, ${s.length - MAX_RESULT} more characters]"
fun lf(s: String) = s.replace("\r\n", "\n").replace('\r', '\n')

/** Real path of a file that may not exist yet: links are resolved on the part that exists. */
fun real(file: Path): Path = try { file.toRealPath() } catch (_: NoSuchFileException) {
    // a link to a missing target is refused: writing through it would create a file somewhere else
    if (Files.exists(file, LinkOption.NOFOLLOW_LINKS)) throw IOException("Refused: $file is a broken link.")
    file.parent?.let { real(it).resolve(file.fileName) } ?: file
}

/** Absolute path of a file named by the model. Throws outside the folders of the project, links included. */
fun resolve(roots: List<Path>, name: String): Path {
    val file = roots.first().resolve(name.trim().removeSurrounding("\"").ifEmpty { "." }).toAbsolutePath().normalize()
    val real = roots.map(::real)
    // the name first: looking at a network path (\\server\share) is already a connection to that server
    if ((roots + real).any { file.startsWith(it) } && real(file).let { target -> real.any { target.startsWith(it) } }) return file
    throw IOException("Refused: $file is outside the folders of the project.")
}

/** Files that the IDE, git, the build tool or a container run by themselves: "always allow edits" never covers them. */
fun isSensitive(file: Path): Boolean {
    val parts = file.map { it.toString().trimEnd('.', ' ').lowercase() }
    if (parts.any { it in setOf(".git", ".idea", ".run", ".vscode", ".husky", ".devcontainer", ".mvn") }) return true
    return parts.lastOrNull().orEmpty().let { n -> listOf(".code-workspace", ".iml", ".ipr", ".run.xml", ".gradle", ".gradle.kts").any(n::endsWith) || n == "gradle-wrapper.properties" }
}

fun readDisk(file: Path): FileText {
    if (file.isDirectory()) throw IOException("$file is a folder.")
    val size = Files.size(file)
    if (size > MAX_FILE) throw IOException("File too big ($size bytes).")
    val bytes = Files.readAllBytes(file)
    if (bytes.contains(0)) throw IOException("Not a text file.")
    return try { FileText(lf(Charsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(bytes)).toString().removePrefix("\uFEFF"))) }
    catch (_: CharacterCodingException) { FileText(lf(String(bytes, Charsets.ISO_8859_1)), readOnly = true) }
}

fun replaceOnce(text: String, old: String, new: String): String {
    val find = lf(old)
    require(find.isNotEmpty()) { "old_string is empty." }
    val at = text.indexOf(find)
    require(at >= 0) { "old_string was not found in the file." }
    require(text.indexOf(find, at + 1) < 0) { "old_string appears several times: add more context." }
    return text.substring(0, at) + lf(new) + text.substring(at + find.length)
}

/** A line given to a regex written by the model: some take forever, reading a character is where they can be stopped. */
private class Guarded(private val s: CharSequence, private val check: () -> Unit) : CharSequence by s {
    override fun get(index: Int): Char { check(); return s[index] }
    override fun subSequence(startIndex: Int, endIndex: Int) = s.subSequence(startIndex, endIndex)
    override fun toString() = s.toString()
}

private fun globRegex(glob: String) = Regex(Regex("""\*\*/|\*\*|\*|\?|[^*?]+""").findAll(glob).joinToString("") {
    when (it.value) { "**/" -> "(?:.*/)?"; "**" -> ".*"; "*" -> "[^/]*"; "?" -> "[^/]"; else -> Regex.escape(it.value) }
}, RegexOption.IGNORE_CASE)

private suspend fun search(root: Path, pattern: String, glob: String): String {
    val context: CoroutineContext = coroutineContext
    val rx = Regex(pattern)
    val name = glob.ifEmpty { null }?.let(::globRegex)
    val end = System.nanoTime() + SEARCH_SECONDS * 1_000_000_000L
    val check = {
        context.ensureActive()
        if (System.nanoTime() > end) throw IOException("Search took too long: use a simpler regex or a smaller folder.")
    }
    var n = 0
    val sometimes = { if (++n and 1023 == 0) check() }
    val hits = mutableListOf<String>()

    fun look(file: Path) {
        val rel = if (file == root) file.name else root.relativize(file).joinToString("/")
        if (name != null && !name.matches(if ('/' in glob) rel else file.name)) return
        val text = try { if (Files.size(file) > 2_000_000) return else Files.readAllBytes(file).toString(Charsets.UTF_8) } catch (_: IOException) { return }
        if ('\u0000' in text) return
        for ((i, line) in text.lineSequence().withIndex()) {
            if (hits.size >= MAX_HITS) return
            val found = try { rx.containsMatchIn(Guarded(line, sometimes)) } catch (_: StackOverflowError) { throw IOException("This regex is too complex for a long line: use a simpler one.") }
            if (found) hits += "$rel:${i + 1}: ${line.trim().take(400)}"
        }
    }
    if (!root.isDirectory()) look(root)
    // links are not followed: they could lead out of the project
    else Files.walkFileTree(root, object : SimpleFileVisitor<Path>() {
        override fun preVisitDirectory(dir: Path, attrs: BasicFileAttributes) = if (dir != root && dir.name.lowercase() in SKIP) FileVisitResult.SKIP_SUBTREE else FileVisitResult.CONTINUE
        override fun visitFileFailed(file: Path, exc: IOException) = FileVisitResult.CONTINUE
        override fun postVisitDirectory(dir: Path, exc: IOException?) = FileVisitResult.CONTINUE
        override fun visitFile(file: Path, attrs: BasicFileAttributes): FileVisitResult {
            check()
            if (attrs.isRegularFile) look(file)
            return if (hits.size >= MAX_HITS) FileVisitResult.TERMINATE else FileVisitResult.CONTINUE
        }
    })
    if (hits.size >= MAX_HITS) hits += "… ($MAX_HITS results at most)"
    return hits.joinToString("\n").ifEmpty { "No result." }
}

private suspend fun exec(command: String, folder: Path, seconds: Int): String {
    val windows = System.getProperty("os.name").startsWith("Windows")
    val line = if (windows) listOf("powershell.exe", "-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8; \$ProgressPreference='SilentlyContinue'; $command")
    else listOf("/bin/sh", "-c", command)
    // GeneralCommandLine: quotes that survive Windows, and the PATH of the terminal on a Mac
    val process = GeneralCommandLine(line).withWorkDirectory(folder.toFile()).withRedirectErrorStream(true).createProcess()
    process.outputStream.close()
    val out = StringBuffer()
    val reader = thread(isDaemon = true, name = "CAMRA command") {
        val buffer = CharArray(8192)
        try {
            process.inputStream.reader().use { while (true) { val n = it.read(buffer); if (n < 0) break; if (out.length < MAX_RESULT * 4) out.append(buffer, 0, n) } }
        } catch (_: IOException) { /* closed by the stop below */ }
    }
    val end = System.nanoTime() + seconds * 1_000_000_000L
    fun left() = ((end - System.nanoTime()) / 1_000_000).coerceAtLeast(1)
    var done = false
    try {
        // the output ends with the last process that holds it, not with the first one
        done = runInterruptible { reader.join(left()); !reader.isAlive && process.waitFor(left(), TimeUnit.MILLISECONDS) }
    } finally {
        if (!done) {
            val started = process.descendants().toList()
            process.destroyForcibly()
            started.forEach { it.destroyForcibly() }
        }
    }
    if (!done) reader.join(1000)
    return trunc(out.toString().ifEmpty { "(no output)\n" }) + if (done) "\n[exit code ${process.exitValue()}]" else "\n[stopped after $seconds s]"
}

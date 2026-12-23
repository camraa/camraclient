package fr.camra.jetbrains

import com.intellij.codeInsight.daemon.DaemonCodeAnalyzer
import com.intellij.codeInsight.daemon.impl.DaemonCodeAnalyzerEx
import com.intellij.codeInsight.daemon.impl.HighlightInfo
import com.intellij.lang.annotation.HighlightSeverity
import com.intellij.openapi.application.EDT
import com.intellij.openapi.application.readAction
import com.intellij.openapi.editor.Document
import com.intellij.openapi.editor.impl.DocumentMarkupModel
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VfsUtil
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.psi.PsiManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.nio.file.Path

private const val ANALYSIS_MS = 15_000L

/** Errors and warnings on screen: 1-based line → text. In a read action. */
fun problemsOf(project: Project, document: Document): List<Pair<Int, HighlightInfo>> =
    DocumentMarkupModel.forDocument(document, project, false)?.allHighlighters.orEmpty().mapNotNull { h ->
        val info = HighlightInfo.fromRangeHighlighter(h)
        if (info == null || !h.isValid || info.description.isNullOrBlank() || info.severity < HighlightSeverity.WARNING) null
        else document.getLineNumber(h.startOffset.coerceAtMost(document.textLength)) + 1 to info
    }.sortedBy { it.first }

/** What the tools need from the IDE, for one conversation. */
class IdeHost(private val chat: Chat, private val conv: Conversation) : Host {
    private val project = chat.project
    override val roots = chat.roots

    /** A document with unsaved changes is read as the user sees it. */
    override suspend fun read(file: Path): String? = readAction {
        val documents = FileDocumentManager.getInstance()
        LocalFileSystem.getInstance().findFileByNioFile(file)?.let(documents::getCachedDocument)?.takeIf(documents::isDocumentUnsaved)?.text
    }

    override suspend fun approve(request: Request) = chat.approve(conv, request)
    override suspend fun apply(change: EditRequest) = applyChange(project, change)
    override suspend fun beforeCommand() = withContext(Dispatchers.EDT) { FileDocumentManager.getInstance().saveAllDocuments() }
    override suspend fun afterCommand() {
        val folders = roots.mapNotNull { LocalFileSystem.getInstance().findFileByNioFile(it) }
        VfsUtil.markDirtyAndRefresh(true, true, false, *folders.toTypedArray())
    }

    /** The IDE only analyses the files open in the editor: the one asked for is opened, without taking the focus. */
    override suspend fun problems(file: Path?): String {
        val editors = FileEditorManager.getInstance(project)
        val files = if (file == null) editors.openFiles.filter { it.isInLocalFileSystem } else {
            val one = withContext(Dispatchers.EDT) {
                LocalFileSystem.getInstance().refreshAndFindFileByNioFile(file)?.takeIf { !it.isDirectory }?.also { if (!editors.isFileOpen(it)) editors.openFile(it, false) }
            }
            listOf(one ?: return "Error: no such file: $file")
        }
        val late = withTimeoutOrNull(ANALYSIS_MS) { while (!files.all { analysed(it) }) delay(200) } == null
        val rows = readAction {
            files.flatMap { f ->
                val document = FileDocumentManager.getInstance().getDocument(f) ?: return@flatMap listOf()
                problemsOf(project, document).map { (line, info) -> "${chat.relative(f)}:$line: ${if (info.severity >= HighlightSeverity.ERROR) "Error" else "Warning"}: ${info.description}" }
            }.distinct().take(300)
        }
        return (rows + if (late) listOf("[the analysis of the IDE is not finished: this list may be incomplete]") else listOf()).joinToString("\n")
    }

    /** A file in a background tab is only analysed once on screen: its last known problems are used. */
    private suspend fun analysed(file: VirtualFile): Boolean = readAction {
        if (!file.isValid || file !in FileEditorManager.getInstance(project).selectedFiles) return@readAction true
        val psi = PsiManager.getInstance(project).findFile(file) ?: return@readAction true
        val daemon = DaemonCodeAnalyzer.getInstance(project)
        !daemon.isHighlightingAvailable(psi) || (daemon as DaemonCodeAnalyzerEx).isErrorAnalyzingFinished(psi)
    }
}

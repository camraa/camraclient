package fr.camra.jetbrains

import com.intellij.diff.DiffContentFactory
import com.intellij.diff.editor.SimpleDiffVirtualFile
import com.intellij.diff.requests.SimpleDiffRequest
import com.intellij.openapi.application.EDT
import com.intellij.openapi.command.WriteCommandAction
import com.intellij.openapi.editor.Document
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileTypes.FileTypeManager
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.ReadonlyStatusHandler
import com.intellij.openapi.vfs.VfsUtil
import com.intellij.psi.PsiDocumentManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import java.io.IOException
import java.nio.file.Path

// Shows a proposed change as a diff of the IDE, and applies it as an edit the user can undo with Ctrl+Z.

/** Opens the diff in a tab, without taking the focus. Returns what closes it. */
suspend fun showDiff(project: Project, name: String, before: String, after: String): suspend () -> Unit = withContext(Dispatchers.EDT) {
    val type = FileTypeManager.getInstance().getFileTypeByFileName(name)
    val content = DiffContentFactory.getInstance()
    val title = T("{0} (CAMRA proposal)", name)
    val diff = SimpleDiffVirtualFile(SimpleDiffRequest(title, content.create(project, lf(before), type), content.create(project, lf(after), type), name, title))
    val editors = FileEditorManager.getInstance(project)
    val previous = editors.selectedFiles.firstOrNull()
    editors.openFile(diff, false);
    {
        withContext(Dispatchers.EDT) {
            val onScreen = diff in editors.selectedFiles
            editors.closeFile(diff)
            if (onScreen && previous != null && previous.isValid && editors.isFileOpen(previous)) editors.openFile(previous, false)
        }
    }
}

/** Replaces only the part that differs, so that the cursor, folds and breakpoints elsewhere stay in place. On the EDT. */
fun replaceIn(project: Project, document: Document, before: String, after: String) {
    val start = before.commonPrefixWith(after).length
    val end = minOf(before.commonSuffixWith(after).length, minOf(before.length, after.length) - start)
    WriteCommandAction.runWriteCommandAction(project, "CAMRA", null, {
        document.replaceString(start, before.length - end, after.substring(start, after.length - end))
        PsiDocumentManager.getInstance(project).commitDocument(document)
    })
}

suspend fun applyChange(project: Project, change: EditRequest): String = withContext(Dispatchers.EDT) {
    val (file, before, after) = Triple(change.file, change.before, change.after)
    val files = LocalFileSystem.getInstance()
    if (before == null) {
        WriteCommandAction.writeCommandAction(project).withName("CAMRA").run<IOException> {
            val dir = VfsUtil.createDirectoryIfMissing(file.parent.toString()) ?: throw IOException("Cannot create ${file.parent}")
            VfsUtil.saveText(dir.createChildData("CAMRA", file.fileName.toString()), after)
        }
        onDisk(file, lf(after))
        return@withContext ""
    }
    val target = files.refreshAndFindFileByNioFile(file) ?: throw IOException("The IDE cannot open $file")
    target.refresh(false, false)
    val documents = FileDocumentManager.getInstance()
    val document = documents.getDocument(target) ?: throw IOException("The IDE cannot edit this file as text: $file")
    if (ReadonlyStatusHandler.getInstance(project).ensureFilesWritable(listOf(target)).hasReadonlyFiles()) throw IOException("This file is read-only: $file")
    if (document.text != before) throw IOException("the file changed in the meantime. Read it again before editing it.")
    replaceIn(project, document, before, after)
    documents.saveDocument(document)
    if (documents.isDocumentUnsaved(document)) return@withContext "Edited but not saved: $file"
    onDisk(file, document.text)
    ""
}

/** Since 2026.2 the IDE writes files a little later: the next command of the agent must see them. */
private suspend fun onDisk(file: Path, text: String) = withContext(Dispatchers.IO) {
    repeat(40) {
        if (runCatching { readDisk(file).text }.getOrNull() == text) return@withContext
        delay(50)
    }
}

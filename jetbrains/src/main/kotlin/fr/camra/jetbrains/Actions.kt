package fr.camra.jetbrains

import com.intellij.codeInsight.intention.IntentionAction
import com.intellij.codeInsight.intention.LowPriorityAction
import com.intellij.codeInsight.intention.preview.IntentionPreviewInfo
import com.intellij.icons.AllIcons
import com.intellij.lang.annotation.HighlightSeverity
import com.intellij.notification.NotificationType
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.actionSystem.DefaultActionGroup
import com.intellij.openapi.application.EDT
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.editor.Editor
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.util.TextRange
import com.intellij.platform.ide.progress.withBackgroundProgress
import com.intellij.psi.PsiFile
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import javax.swing.Icon

/** The texts follow the language chosen for CAMRA, which can be another one than the language of the IDE. */
abstract class CamraAction(private val label: String, icon: Icon? = null) : DumbAwareAction(T(label), null, icon) {
    override fun getActionUpdateThread() = ActionUpdateThread.BGT
    override fun update(e: AnActionEvent) { e.presentation.text = T(label); e.presentation.isEnabledAndVisible = e.project != null }
}

class NewChatAction : CamraAction("cmd.newChat", AllIcons.General.Add) {
    override fun actionPerformed(e: AnActionEvent) { e.project?.service<Chat>()?.newChat() }
}
class HistoryAction : CamraAction("cmd.history", AllIcons.Vcs.History) {
    override fun actionPerformed(e: AnActionEvent) { e.project?.service<Chat>()?.history() }
}
class SignInAction : CamraAction("cmd.signIn") {
    override fun actionPerformed(e: AnActionEvent) = Account.get().signIn(e.project)
}
class EnterKeyAction : CamraAction("cmd.enterKey") {
    override fun actionPerformed(e: AnActionEvent) = Account.get().enterKey(e.project)
}
class SignOutAction : CamraAction("cmd.signOut") {
    override fun update(e: AnActionEvent) { super.update(e); e.presentation.isEnabledAndVisible = Account.get().key.value.isNotEmpty() }
    override fun actionPerformed(e: AnActionEvent) = Account.get().signOut()
}
class SettingsAction : CamraAction("Settings…") {
    override fun actionPerformed(e: AnActionEvent) = ShowSettingsUtil.getInstance().showSettingsDialog(e.project, CamraConfigurable::class.java)
}

fun accountActions() = DefaultActionGroup(SignInAction(), EnterKeyAction(), SignOutAction(), SettingsAction())

/** On the code of the editor: the selection, or the whole file. */
abstract class CodeAction(label: String) : CamraAction(label) {
    override fun update(e: AnActionEvent) { super.update(e); if (e.getData(CommonDataKeys.EDITOR) == null) e.presentation.isEnabledAndVisible = false }
    override fun actionPerformed(e: AnActionEvent) { run(e.project ?: return, e.getData(CommonDataKeys.EDITOR) ?: return) }
    abstract fun run(project: Project, editor: Editor)
}

private fun ask(project: Project, editor: Editor, prompt: String) = project.service<Chat>().run { ask(prompt, attachment(editor.document, editor)) }

class AddToChatAction : CodeAction("cmd.addSelection") {
    override fun run(project: Project, editor: Editor) = project.service<Chat>().run { attach(attachment(editor.document, editor)) }
}
class ExplainAction : CodeAction("cmd.explain") {
    override fun run(project: Project, editor: Editor) = ask(project, editor, T("Explain this code."))
}
class WriteTestsAction : CodeAction("cmd.tests") {
    override fun run(project: Project, editor: Editor) = ask(project, editor, T("Write tests for this code, with the test tools already used in the project."))
}
class FixAction : CodeAction("cmd.fix") {
    override fun run(project: Project, editor: Editor) = fix(project, editor)
}
class EditAction : CodeAction("cmd.edit") {
    override fun update(e: AnActionEvent) { super.update(e); if (e.getData(CommonDataKeys.EDITOR)?.isViewer == true) e.presentation.isEnabled = false }
    override fun run(project: Project, editor: Editor) = project.service<Editing>().start(editor)
}

private fun fix(project: Project, editor: Editor) {
    val document = editor.document
    val s = editor.selectionModel
    val lines = if (s.hasSelection()) document.getLineNumber(s.selectionStart) + 1..document.getLineNumber(s.selectionEnd) + 1 else null
    val list = problemsOf(project, document).filter { lines == null || it.first in lines }.take(20).joinToString("\n") { (line, info) -> "- ${T("line {0}", line)}: ${info.description}" }
    ask(project, editor, if (list.isEmpty()) T("Find and fix the bugs in this code.") else T("Fix these problems:") + "\n" + list)
}

// ---------------------------------------------------------------- light bulb
abstract class CamraIntention(private val label: String) : IntentionAction, LowPriorityAction, DumbAware {
    override fun getText() = T(label)
    override fun getFamilyName() = T(label)
    override fun startInWriteAction() = false
    override fun generatePreview(project: Project, editor: Editor, file: PsiFile): IntentionPreviewInfo = IntentionPreviewInfo.EMPTY
}
class FixIntention : CamraIntention("Fix with CAMRA") {
    override fun isAvailable(project: Project, editor: Editor?, file: PsiFile?): Boolean {
        if (editor == null || file == null) return false
        val at = editor.caretModel.offset
        return problemsOf(project, editor.document).any { (_, info) -> info.severity >= HighlightSeverity.WARNING && at in info.startOffset..info.endOffset }
    }
    override fun invoke(project: Project, editor: Editor?, file: PsiFile?) { fix(project, editor ?: return) }
}
class EditIntention : CamraIntention("Edit with CAMRA") {
    override fun isAvailable(project: Project, editor: Editor?, file: PsiFile?) = editor != null && file != null && editor.selectionModel.hasSelection()
    override fun invoke(project: Project, editor: Editor?, file: PsiFile?) { project.service<Editing>().start(editor ?: return) }
}

// ---------------------------------------------------------------- edit the selection
@Service(Service.Level.PROJECT)
class Editing(private val project: Project, private val scope: CoroutineScope) {
    fun start(editor: Editor) {
        scope.launch(Dispatchers.EDT) {
            try { edit(editor) } catch (e: CancellationException) { throw e } catch (e: Exception) { project.service<Chat>().showError(e) }
        }
    }

    private suspend fun edit(editor: Editor) {
        val chat = project.service<Chat>()
        if (!chat.signedIn) return chat.reveal()
        val document = editor.document
        val s = editor.selectionModel
        // no selection: the current line. Whole lines, so that the model sees the indentation.
        val first = document.getLineNumber(s.selectionStart)
        val last = document.getLineNumber(s.selectionEnd)
        val wish = Messages.showInputDialog(project, T("What should change?") + "\n" + T("Example: handle errors, add types, make it faster…"), T("CAMRA: edit lines {0} to {1}", first + 1, last + 1), null)?.trim()
        if (wish.isNullOrEmpty()) return
        val file = FileDocumentManager.getInstance().getFile(document)
        val name = file?.let(chat::relative) ?: "text"
        val before = document.text
        val start = document.getLineStartOffset(first)
        val end = document.getLineEndOffset(last)
        fun lines(from: Int, to: Int) = (from.coerceAtLeast(0) until to.coerceAtMost(document.lineCount)).joinToString("") { document.getText(TextRange(document.getLineStartOffset(it), document.getLineEndOffset(it))) + "\n" }
        val system = "You edit code inside an editor. You get a piece of a file, what comes before and after it, and an instruction. " +
            "Answer with ONLY the code that replaces the piece: no explanation, no Markdown fence, same indentation and style. Never repeat the code before or after."
        val user = "File: $name (${language(file)})\n\n<before>\n${lines(first - 80, first)}</before>\n\n<piece>\n${before.substring(start, end)}\n</piece>\n\n<after>\n${lines(last + 1, last + 81)}</after>\n\nInstruction: $wish"
        val messages = GSON.toJsonTree(listOf(mapOf("role" to "system", "content" to system), mapOf("role" to "user", "content" to user))).asJsonArray
        val answer = withBackgroundProgress(project, T("CAMRA is writing the change…"), true) { Account.get().api.chat(chat.model, messages, effort = CamraSettings.get().effort) }.content
        chat.refresh()
        fun warn(text: String, type: NotificationType = NotificationType.WARNING) { notify(project, text, type) }
        if (answer.isBlank()) return warn(T("The model returned nothing."))
        val after = before.substring(0, start) + lf(onlyCode(answer)) + before.substring(end)
        if (document.text != before) return warn(T("The file changed in the meantime: nothing was applied."))
        if (after == before) return warn(T("The model suggests no change."), NotificationType.INFORMATION)

        val close = showDiff(project, file?.name ?: name, before, after)
        val yes = CompletableDeferred<Boolean>()
        val question = notify(project, T("Apply this change to {0}?", escape(name)), NotificationType.INFORMATION, T("Apply") to { yes.complete(true) }, T("Discard") to { yes.complete(false) })
        question.whenExpired { yes.complete(false) }
        val apply = try { yes.await() } finally { withContext(NonCancellable) { question.expire(); close() } }
        if (!apply) return
        if (document.text != before) return warn(T("The file changed in the meantime: nothing was applied."))
        if (!FileDocumentManager.getInstance().requestWriting(document, project)) return
        replaceIn(project, document, before, after)
        if (!editor.isDisposed) editor.contentComponent.requestFocusInWindow()
    }
}

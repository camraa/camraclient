package fr.camra.jetbrains

import com.google.gson.JsonObject
import com.intellij.ide.ui.LafManagerListener
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.service
import com.intellij.openapi.diagnostic.logger
import com.intellij.openapi.editor.DefaultLanguageHighlighterColors
import com.intellij.openapi.editor.colors.EditorColorsListener
import com.intellij.openapi.editor.colors.EditorColorsManager
import com.intellij.openapi.editor.colors.TextAttributesKey
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Disposer
import com.intellij.openapi.wm.ToolWindow
import com.intellij.openapi.wm.ToolWindowFactory
import com.intellij.ui.ColorUtil
import com.intellij.ui.JBColor
import com.intellij.ui.components.JBLabel
import com.intellij.ui.content.ContentFactory
import com.intellij.ui.jcef.JBCefApp
import com.intellij.ui.jcef.JBCefBrowser
import com.intellij.ui.jcef.JBCefBrowserBase
import com.intellij.ui.jcef.JBCefJSQuery
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.NamedColorUtil
import com.intellij.util.ui.UIUtil
import java.awt.BorderLayout
import java.awt.Color
import java.security.SecureRandom
import java.util.Base64
import java.util.HexFormat
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.SwingConstants
import javax.swing.Timer

private const val PATIENCE = 8   // seconds, twice as long at each new browser
private const val RESTARTS = 3

class ChatToolWindow : ToolWindowFactory, DumbAware {
    override fun createToolWindowContent(project: Project, toolWindow: ToolWindow) {
        val component: JComponent = if (JBCefApp.isSupported()) Page(project.service<Chat>(), toolWindow.disposable).component
        else JBLabel("<html><center>${escape(T(NO_JCEF))}</center></html>", SwingConstants.CENTER).apply { border = JBUI.Borders.empty(16) }
        val content = ContentFactory.getInstance().createContent(component, null, false)
        content.isCloseable = false
        toolWindow.contentManager.addContent(content)
        toolWindow.setTitleActions(listOf(NewChatAction(), HistoryAction()))
        toolWindow.setAdditionalGearActions(accountActions())
    }
}

private const val NO_JCEF = "This IDE has no embedded browser (JCEF), CAMRA needs it. Use the JetBrains runtime with JCEF: Help, Find Action, \"Choose Boot Java Runtime\"."

/** The page of the VS Code extension in the browser of the IDE: page.js stands for the VS Code API, theme() for its colours. */
class Page(private val chat: Chat, parent: Disposable) : Disposable {
    val component = JPanel(BorderLayout())
    @Volatile private lateinit var browser: JBCefBrowser
    /** Nothing is run in the browser before the page is there: it asks for everything itself when it is ready. */
    @Volatile private var ready = false
    private var waited = 0
    private var restarts = 0

    init {
        Disposer.register(parent, this)
        chat.page = this
        open()
        // The first browser of an IDE sometimes hangs before it has read anything of the page (seen on Linux, 2025.3): another one then works.
        val watch = Timer(1000, null)
        watch.addActionListener {
            if (ready || restarts == RESTARTS) watch.stop()
            else if (component.isShowing && ++waited >= PATIENCE shl restarts) {
                restarts++
                waited = 0
                logger<Page>().warn("The page did not answer: new browser ($restarts)")
                component.removeAll()
                Disposer.dispose(browser)
                open()
                component.revalidate()
            }
        }
        watch.start()
        Disposer.register(this) { watch.stop() }

        val bus = ApplicationManager.getApplication().messageBus.connect(this)
        bus.subscribe(LafManagerListener.TOPIC, LafManagerListener { restyle() })
        bus.subscribe(EditorColorsManager.TOPIC, EditorColorsListener { restyle() })
    }

    private fun open() {
        val b = JBCefBrowser()
        browser = b
        Disposer.register(this, b)
        b.setOpenLinksInExternalBrowser(true)
        b.setProperty(JBCefBrowserBase.Properties.NO_CONTEXT_MENU, true)
        val query = JBCefJSQuery.create(b as JBCefBrowserBase)
        Disposer.register(b, query)
        query.addHandler { s ->
            if (b === browser) parseObject(s)?.let { m -> if (m["type"].text() == "ready") ready = true; chat.receive(m) }
            null
        }
        component.add(b.component)
        b.loadHTML(html(query.inject("s")))
    }

    override fun dispose() { if (chat.page === this) chat.page = null }

    /** The JSON of [GSON] escapes what could end the script. */
    fun post(message: JsonObject) = run("window.dispatchEvent(new MessageEvent('message', { data: $message }))")
    private fun restyle() = run("document.getElementById('theme').textContent = ${GSON.toJson(theme())}")
    private fun run(script: String) { if (ready && !browser.isDisposed) browser.cefBrowser.executeJavaScript(script, "camra", 0) }

    private fun html(send: String): String {
        val nonce = HexFormat.of().formatHex(ByteArray(16).also { SecureRandom().nextBytes(it) })
        fun script(text: String) = "<script nonce=\"$nonce\">$text</script>"
        val icon = Base64.getEncoder().encodeToString(bytes("icon.png"))
        return """<!DOCTYPE html><html lang="${L10n.language}"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'nonce-$nonce'">
<style id="theme">${theme()}</style><style>${text("chat.css")}</style></head>
<body data-icon="data:image/png;base64,$icon"><main id="log" aria-live="polite"></main><section id="ask"></section><footer id="composer"></footer>
${script("window.camraSend = (s) => { $send };")}${script(text("page.js"))}${script(text("md.js"))}${script(text("chat.js"))}</body></html>"""
    }

    private fun bytes(name: String) = Page::class.java.getResourceAsStream("/page/$name")!!.use { it.readAllBytes() }
    private fun text(name: String) = String(bytes(name))
}

/** The colours chat.css expects from VS Code, taken from the theme of the IDE. */
fun theme(): String {
    val scheme = EditorColorsManager.getInstance().globalScheme
    fun css(c: Color?) = c?.let { "#" + ColorUtil.toHex(it, it.alpha < 255) }
    fun code(key: TextAttributesKey) = css(scheme.getAttributes(key)?.foregroundColor ?: scheme.defaultForeground)
    fun ui(name: String, default: Color) = css(JBColor.namedColor(name, default))
    val background = UIUtil.getPanelBackground()
    val colours = mapOf(
        "foreground" to css(UIUtil.getLabelForeground()), "descriptionForeground" to css(UIUtil.getContextHelpForeground()),
        "errorForeground" to css(NamedColorUtil.getErrorForeground()), "inputValidation-errorBorder" to ui("Component.errorFocusColor", NamedColorUtil.getErrorForeground()),
        "focusBorder" to css(JBUI.CurrentTheme.Focus.focusColor()), "textLink-foreground" to css(JBUI.CurrentTheme.Link.Foreground.ENABLED),
        "widget-border" to css(JBColor.border()), "input-border" to ui("Component.borderColor", JBColor.border()),
        "input-background" to css(UIUtil.getTextFieldBackground()), "input-foreground" to css(UIUtil.getTextFieldForeground()),
        "input-placeholderForeground" to css(UIUtil.getContextHelpForeground()),
        "dropdown-background" to css(UIUtil.getListBackground()), "dropdown-foreground" to css(UIUtil.getListForeground()),
        "button-secondaryBackground" to css(JBUI.CurrentTheme.ActionButton.hoverBackground()), "button-secondaryForeground" to css(UIUtil.getLabelForeground()),
        "button-secondaryHoverBackground" to css(JBUI.CurrentTheme.ActionButton.pressedBackground()), "toolbar-hoverBackground" to css(JBUI.CurrentTheme.ActionButton.hoverBackground()),
        "badge-background" to css(JBUI.CurrentTheme.ActionButton.pressedBackground()), "badge-foreground" to css(UIUtil.getLabelForeground()),
        "editor-background" to css(scheme.defaultBackground), "editorWidget-background" to css(scheme.defaultBackground),
        "symbolIcon-keywordForeground" to code(DefaultLanguageHighlighterColors.KEYWORD),
        "debugTokenExpression-string" to code(DefaultLanguageHighlighterColors.STRING), "debugTokenExpression-number" to code(DefaultLanguageHighlighterColors.NUMBER),
    ).filterValues { it != null }
    fun family(name: String) = name.filter { it.isLetterOrDigit() || it in " -_." }
    val text = UIUtil.getLabelFont()
    val fonts = mapOf(
        "font-family" to "'${family(text.family)}', Inter, 'Segoe UI', system-ui, sans-serif", "font-size" to "${text.size}px",
        "editor-font-family" to "'${family(scheme.editorFontName)}', 'JetBrains Mono', Consolas, Menlo, monospace", "editor-font-size" to "${maxOf(11, scheme.editorFontSize - 1)}px",
    )
    val dark = ColorUtil.isDark(background)
    return ":root { color-scheme: ${if (dark) "dark" else "light"}; ${(colours + fonts).entries.joinToString(" ") { (k, v) -> "--vscode-$k: $v;" }} } body { background: ${css(background)}; }"
}

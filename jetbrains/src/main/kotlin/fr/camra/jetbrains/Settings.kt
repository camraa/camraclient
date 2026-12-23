package fr.camra.jetbrains

import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.PersistentStateComponent
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.State
import com.intellij.openapi.components.Storage
import com.intellij.openapi.components.service
import com.intellij.openapi.options.BoundConfigurable
import com.intellij.openapi.project.ProjectManager
import com.intellij.openapi.ui.DialogPanel
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.bindItem
import com.intellij.ui.dsl.builder.bindText
import com.intellij.ui.dsl.builder.columns
import com.intellij.ui.dsl.builder.panel
import com.intellij.ui.dsl.builder.rows
import com.intellij.ui.dsl.listCellRenderer.textListCellRenderer
import com.intellij.util.xmlb.XmlSerializerUtil

/** Settings of the IDE, never of a project: a project must not be able to redirect the API key to another address. */
@Service(Service.Level.APP)
@State(name = "Camra", storages = [Storage("camra.xml")])
class CamraSettings : PersistentStateComponent<CamraSettings> {
    var language = ""
    var effort = ""
    var instructions = ""
    var baseUrl = BASE_URL
    var siteUrl = SITE_URL
    var model = FALLBACK_MODELS.first()
    var chatOnly = false

    override fun getState() = this
    override fun loadState(state: CamraSettings) = XmlSerializerUtil.copyBean(state, this)

    companion object {
        const val BASE_URL = "https://api.camra.fr/v1"
        const val SITE_URL = "https://camra.fr"
        fun get(): CamraSettings = service()
    }
}

class CamraConfigurable : BoundConfigurable("CAMRA") {
    override fun createPanel(): DialogPanel = panel {
        val s = CamraSettings.get()
        fun choice(names: Map<String, String>) = textListCellRenderer<String?> { names[it] }
        val languages = mapOf("" to T("Automatic")) + L10n.LANGUAGES
        val efforts = mapOf("" to T("effort.default"), "low" to T("effort.low"), "medium" to T("effort.medium"), "high" to T("effort.high"))
        row(T("Language of CAMRA")) { comboBox(languages.keys.toList(), choice(languages)).bindItem({ s.language }, { s.language = it.orEmpty() }) }
        row { label(T("cfg.effort")) }
        row { comboBox(efforts.keys.toList(), choice(efforts)).bindItem({ s.effort }, { s.effort = it.orEmpty() }) }
        row { label(T("cfg.instructions")) }
        row { textArea().rows(5).align(AlignX.FILL).bindText(s::instructions) }
        row { label(T("cfg.baseUrl")) }
        row { textField().columns(40).bindText({ s.baseUrl }, { s.baseUrl = it.trim().ifEmpty { CamraSettings.BASE_URL } }) }
        row { label(T("cfg.siteUrl")) }
        row { textField().columns(40).bindText({ s.siteUrl }, { s.siteUrl = it.trim().ifEmpty { CamraSettings.SITE_URL } }) }
    }

    override fun apply() {
        super.apply()
        if (ApplicationManager.getApplication().isUnitTestMode) return
        for (p in ProjectManager.getInstance().openProjects) p.service<Chat>().refresh()
    }
}

package fr.camra.jetbrains

import com.google.gson.JsonParser
import com.intellij.DynamicBundle
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap

/**
 * Texts, from the translations of the VS Code extension (copied by build.gradle.kts), plus l10n/jetbrains.json for the few
 * texts that only exist here. The key is the English text, or the name used in package.nls.json ("cmd.edit").
 */
object L10n {
    /** Language of the texts → its name; "" follows the IDE, then the system. */
    val LANGUAGES = linkedMapOf("en" to "English", "fr" to "Français", "es" to "Español", "de" to "Deutsch", "pt-br" to "Português", "it" to "Italiano", "zh-cn" to "简体中文", "ru" to "Русский")
    private val texts = ConcurrentHashMap<String, Map<String, String>>()

    val language: String
        get() {
            val chosen = CamraSettings.get().language
            if (chosen in LANGUAGES) return chosen
            // the IDE only exists in a few languages: most people use it in English on a system in their own language
            val ide = DynamicBundle.getLocale()
            val code = (if (ide.language == "en" || ide.language.isEmpty()) Locale.getDefault() else ide).language
            return LANGUAGES.keys.firstOrNull { it.substringBefore('-') == code } ?: "en"
        }

    /** For toLocaleString() in the page and dates. */
    val locale: Locale get() = Locale.forLanguageTag(language)

    fun of(language: String): Map<String, String> = texts.getOrPut(language) {
        val files = if (language == "en") listOf("package.nls.json") else listOf("package.nls.json", "package.nls.$language.json", "bundle.l10n.$language.json")
        val all = files.fold(mapOf<String, String>()) { m, f -> m + read(f).asMap().mapValues { it.value.asString } }
        all + read("jetbrains.json").asMap().mapNotNull { (k, v) -> v.asJsonObject[language]?.let { k to it.asString } }
    }

    private fun read(name: String) = L10n::class.java.getResourceAsStream("/l10n/$name")!!.reader().use { JsonParser.parseReader(it).asJsonObject }
}

@Suppress("FunctionName")
fun T(text: String, vararg args: Any): String =
    args.foldIndexed(L10n.of(L10n.language)[text] ?: text) { i, s, a -> s.replace("{$i}", a.toString()) }

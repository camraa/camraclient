package fr.camra.jetbrains

import com.intellij.credentialStore.CredentialAttributes
import com.intellij.credentialStore.Credentials
import com.intellij.credentialStore.generateServiceName
import com.intellij.ide.BrowserUtil
import com.intellij.ide.passwordSafe.PasswordSafe
import com.intellij.ide.plugins.PluginManagerCore
import com.intellij.notification.Notification
import com.intellij.notification.NotificationAction
import com.intellij.notification.NotificationGroupManager
import com.intellij.notification.NotificationType
import com.intellij.openapi.application.ApplicationInfo
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.diagnostic.logger
import com.intellij.openapi.extensions.PluginId
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.Messages
import com.intellij.util.net.ssl.CertificateManager
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.InetAddress
import java.net.http.HttpClient
import java.time.Duration
import kotlin.coroutines.cancellation.CancellationException

const val PLUGIN_ID = "fr.camra"
val LOG = logger<Account>()

fun notify(project: Project?, text: String, type: NotificationType = NotificationType.INFORMATION, vararg actions: Pair<String, () -> Unit>): Notification {
    // one that asks something stays on screen
    val n = NotificationGroupManager.getInstance().getNotificationGroup(if (actions.isEmpty()) "CAMRA" else "CAMRA questions").createNotification("CAMRA", text, type)
    for ((label, run) in actions) n.addAction(NotificationAction.create(label) { _, it -> run(); it.expire() })
    n.notify(project)
    return n
}

/** The API key, shared by all the open projects and kept in the password store of the IDE. */
@Service(Service.Level.APP)
class Account(private val scope: CoroutineScope) {
    private val attributes = CredentialAttributes(generateServiceName("CAMRA", "API key"))
    private val state = MutableStateFlow("")
    val key: StateFlow<String> get() = state
    /** Completed once the saved key has been read. */
    val loaded = CompletableDeferred<Unit>()

    /** Goes through the proxy and accepts the certificates set in the IDE (the IDE installs its own ProxySelector). */
    private val http: HttpClient by lazy {
        HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(20)).sslContext(CertificateManager.getInstance().sslContext).build()
    }
    val api = Api({ http }) { CamraSettings.get().baseUrl to state.value }

    init {
        scope.launch(Dispatchers.IO) {
            try { state.value = PasswordSafe.instance.getPassword(attributes).orEmpty() }
            catch (e: CancellationException) { throw e }
            catch (e: Exception) { LOG.warn(e) }
            finally { loaded.complete(Unit) }
        }
    }

    suspend fun save(key: String) {
        loaded.await()
        withContext(Dispatchers.IO) { PasswordSafe.instance.set(attributes, if (key.isEmpty()) null else Credentials("camra", key)) }
        state.value = key
    }

    fun openAccount(page: String) = BrowserUtil.browse("${trimUrl(CamraSettings.get().siteUrl)}/panel/?tab=$page")

    private var signing: Job? = null

    fun signIn(project: Project?) {
        if (signing?.isActive == true) return
        signing = scope.launch(Dispatchers.Default) {
            var shown: Notification? = null
            try {
                val r = link(http, CamraSettings.get().siteUrl, version(), "${ApplicationInfo.getInstance().versionName} · ${host()}") { code, url ->
                    require(Regex("^https?://", RegexOption.IGNORE_CASE).containsMatchIn(url)) { "Bad address" }
                    shown = notify(project, T("Confirm in your browser. The page must show the code {0}.", code), NotificationType.INFORMATION, T("Cancel") to { signing?.cancel() })
                    browse(url)
                }
                when {
                    r.status == "approved" && !r.apiKey.isNullOrEmpty() -> {
                        save(r.apiKey)
                        // the chat shows it by itself, and the message would cover it
                        if (project?.service<Chat>()?.page == null) notify(project, if (r.user.isNullOrEmpty()) T("Signed in to CAMRA.") else T("Signed in to CAMRA as {0}.", escape(r.user)))
                    }
                    r.status == "denied" -> notify(project, T("Sign-in was refused on camra.fr."), NotificationType.WARNING)
                    else -> notify(project, T("The sign-in code has expired. Try again."), NotificationType.WARNING)
                }
            } catch (e: CancellationException) { throw e }
            catch (e: Exception) { notify(project, T("Could not sign in to camra.fr: {0}", escape(e.message ?: e.javaClass.simpleName)), NotificationType.ERROR) }
            finally { shown?.expire() }
        }
    }

    /** Replaced by the tests. */
    var browse: (String) -> Unit = { BrowserUtil.browse(it) }

    fun enterKey(project: Project?) {
        val key = Messages.showPasswordDialog(project, T("You can find it on camra.fr, in your account, under API keys."), T("CAMRA API key"), null)?.trim()
        if (key.isNullOrEmpty()) return
        scope.launch(Dispatchers.Default) {
            val e = catching { Api({ http }) { CamraSettings.get().baseUrl to key }.models() }.exceptionOrNull()
            if (e is ApiError && (e.status == 401 || e.status == 403)) notify(project, T("This API key is not valid."), NotificationType.ERROR)
            else save(key)   // when the API does not answer, keep the key: the chat shows the error if it lasts
        }
    }

    fun signOut() { scope.launch { save("") } }

    private fun version() = PluginManagerCore.getPlugin(PluginId.getId(PLUGIN_ID))?.version ?: "dev"
    private fun host() = runCatching { InetAddress.getLocalHost().hostName }.getOrDefault("PC")

    companion object { fun get(): Account = service() }
}

/** Notifications show HTML. */
fun escape(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")

package fr.camra.jetbrains

import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.future.await
import kotlinx.coroutines.withContext
import java.io.IOException
import java.io.InputStream
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.time.Duration

// CAMRA API (OpenAI-compatible, streamed) and sign-in with camra.fr. Same behaviour as vscode/lib/api.js.

/** Reservation made by the API before it answers: (input + max output) x rate. camra-beast's default max output is
 *  huge, so a normal balance would be refused. Same cap as the desktop app (ApiClient.CapOutput). */
private const val MAX_OUTPUT = 32000
val FALLBACK_MODELS = listOf("camra-gpt", "camra-arion", "camra-beast")

class ApiError(val status: Int, message: String) : IOException(message)
class ToolCall(var id: String = "", var name: String = "", var args: String = "")
class Answer(val content: String, val toolCalls: List<ToolCall>)

fun trimUrl(url: String) = url.trim().trimEnd('/')

fun JsonElement?.obj(): JsonObject? = this as? JsonObject
fun JsonElement?.text(): String? = this?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isString }?.asString
fun JsonElement?.number(): Long? = this?.takeIf { it.isJsonPrimitive && it.asJsonPrimitive.isNumber }?.asDouble?.toLong()
fun json(vararg pairs: Pair<String, Any?>) = JsonObject().apply { for ((k, v) in pairs) add(k, GSON.toJsonTree(v)) }

fun parseObject(s: String): JsonObject? = runCatching { JsonParser.parseString(s) }.getOrNull().obj()

private fun errorOf(status: Int, body: String): ApiError {
    val e = parseObject(body)?.get("error")
    return ApiError(status, e.text() ?: e.obj()?.get("message").text() ?: body.take(300).ifBlank { "HTTP $status" })
}

/** Sends the request and gives its body to [read]. Cancelling the coroutine closes the connection. */
private suspend fun <T> HttpClient.call(request: HttpRequest, read: (HttpResponse<InputStream>) -> T): T = coroutineScope {
    val res = sendAsync(request, HttpResponse.BodyHandlers.ofInputStream()).await()
    val reading = async(Dispatchers.IO) {
        try {
            if (res.statusCode() !in 200..299) throw errorOf(res.statusCode(), res.body().reader().readText())
            read(res)
        } catch (e: IOException) {
            ensureActive()   // closed below by a cancellation: not an error
            throw e
        }
    }
    try { reading.await() } finally { withContext(NonCancellable + Dispatchers.IO) { res.body().close() } }
}

/** @param options address and key, read at each call: they can change */
class Api(private val http: () -> HttpClient, private val options: () -> Pair<String, String>) {
    private fun request(path: String): HttpRequest.Builder {
        val (base, key) = options()
        return HttpRequest.newBuilder(URI.create(trimUrl(base) + path)).header("Content-Type", "application/json").header("Authorization", "Bearer $key")
    }

    private suspend fun get(path: String): JsonObject =
        http().call(request(path).timeout(Duration.ofSeconds(20)).build()) { parseObject(it.body().reader().readText()) ?: throw IOException("Bad answer") }

    /** Camra's own models only, like the site and the desktop app. */
    suspend fun models(): List<String> {
        val ids = (get("/models")["data"] as? JsonArray).orEmpty().mapNotNull { it.obj()?.get("id").text() }.filter { it.startsWith("camra-", ignoreCase = true) }
        return ids.distinct().ifEmpty { FALLBACK_MODELS }
    }

    /** Token balance, or null when the API does not give one. */
    suspend fun balance(): Long? {
        val j = get("/account")
        // { remaining_tokens, "…Tokens": { remaining } }: the object is the balance Camra's models use, remaining_tokens the old Regular one
        val own = j.entrySet().firstNotNullOfOrNull { (k, v) -> if (k.endsWith("tokens", ignoreCase = true)) v.obj()?.get("remaining").number() else null }
        return own ?: j["remaining_tokens"].number() ?: j["balance"].number()
    }

    /** Streams one answer. The callbacks run on a background thread. */
    suspend fun chat(model: String, messages: JsonArray, tools: JsonArray? = null, effort: String = "", onText: (String) -> Unit = {}, onReasoning: (String) -> Unit = {}): Answer {
        val payload = json("model" to model, "messages" to messages, "stream" to true, "stream_options" to mapOf("include_usage" to true))
        if (model == "camra-beast") payload.addProperty("max_tokens", MAX_OUTPUT)
        if (tools != null) payload.add("tools", tools)
        if (effort.isNotEmpty()) payload.addProperty("reasoning_effort", effort)

        val content = StringBuilder()
        val calls = sortedMapOf<Int, ToolCall>()
        fun read(part: JsonObject?) {
            if (part == null) return
            (part["reasoning_content"].text() ?: part["reasoning"].text())?.let(onReasoning)
            part["content"].text()?.takeIf { it.isNotEmpty() }?.let { content.append(it); onText(it) }
            (part["tool_calls"] as? JsonArray).orEmpty().forEachIndexed { i, e ->
                val tc = e.obj() ?: return@forEachIndexed
                val c = calls.getOrPut(tc["index"].number()?.toInt() ?: i) { ToolCall() }
                tc["id"].text()?.takeIf { it.isNotEmpty() }?.let { c.id = it }
                c.name += tc["function"].obj()?.get("name").text().orEmpty()
                c.args += tc["function"].obj()?.get("arguments").text().orEmpty()
            }
        }
        fun first(o: JsonObject?, key: String) = (o?.get("choices") as? JsonArray)?.firstOrNull().obj()?.get(key).obj()

        http().call(request("/chat/completions").POST(HttpRequest.BodyPublishers.ofString(payload.toString())).build()) { res ->
            if ("event-stream" in res.headers().firstValue("content-type").orElse("")) {
                for (line in res.body().bufferedReader().lineSequence()) {
                    if (!line.startsWith("data:")) continue
                    val data = line.substring(5).trim()
                    if (data == "[DONE]") break
                    val chunk = parseObject(data) ?: continue
                    chunk["error"]?.takeIf { !it.isJsonNull }?.let { throw ApiError(500, it.obj()?.get("message").text() ?: it.toString()) }
                    read(first(chunk, "delta"))
                }
            } else read(first(parseObject(res.body().reader().readText()), "message"))
        }
        val toolCalls = calls.values.filter { it.name.isNotEmpty() }
        toolCalls.forEachIndexed { i, c ->
            if (c.id.isEmpty()) c.id = "call_${System.currentTimeMillis()}_$i"
            if (c.args.isEmpty()) c.args = "{}"
        }
        return Answer(content.toString(), toolCalls)
    }
}

class LinkResult(val status: String, val apiKey: String? = null, val user: String? = null)

/** "Sign in with camra.fr": same code flow as the desktop app (docs/SITE_INTEGRATION.md, section 1). */
suspend fun link(http: HttpClient, siteUrl: String, version: String, device: String, onCode: suspend (code: String, url: String) -> Unit): LinkResult {
    val site = trimUrl(siteUrl)
    suspend fun post(path: String, body: JsonObject): JsonObject {
        val request = HttpRequest.newBuilder(URI.create(site + path)).header("Content-Type", "application/json")
            .timeout(Duration.ofSeconds(20)).POST(HttpRequest.BodyPublishers.ofString(body.toString())).build()
        return http.call(request) { parseObject(it.body().reader().readText()) ?: throw IOException("Bad answer") }
    }
    val start = post("/api/app/link/start", json("client" to "camra-jetbrains", "version" to version, "device_name" to device.take(64)))
    val code = start["user_code"].text().orEmpty()
    onCode(code, start["verify_url"].text() ?: "$site/app/link/?code=$code")
    val end = System.nanoTime() + (start["expires_in"].number() ?: 600) * 1_000_000_000
    while (System.nanoTime() < end) {
        delay(maxOf(1, start["interval"].number() ?: 3) * 1000)
        try {
            val r = post("/api/app/link/poll", json("code" to start["code"].text()))
            val status = r["status"].text().orEmpty()
            if (status != "pending") return LinkResult(status, r["api_key"].text(), r["user"].obj()?.get("name").text())
        } catch (e: IOException) {
            // the site is restarting, too many requests, connection lost for a moment: try again until the code expires
            if (e is ApiError && e.status < 500 && e.status != 429) throw e
        }
    }
    return LinkResult("expired")
}

private fun JsonArray?.orEmpty(): Iterable<JsonElement> = this ?: emptyList()

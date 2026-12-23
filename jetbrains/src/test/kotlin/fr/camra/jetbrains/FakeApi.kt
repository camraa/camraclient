package fr.camra.jetbrains

import com.google.gson.JsonObject
import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import java.net.InetAddress
import java.net.InetSocketAddress
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors

/** A CAMRA API and site on this computer. */
class FakeApi(var reply: (HttpExchange, JsonObject?) -> Unit) : AutoCloseable {
    class Seen(val path: String, val auth: String?, val body: JsonObject?)

    val seen = CopyOnWriteArrayList<Seen>()
    private val threads = Executors.newCachedThreadPool()
    private val server = HttpServer.create(InetSocketAddress(InetAddress.getLoopbackAddress(), 0), 0).apply {
        executor = threads
        createContext("/") { x ->
            val body = parseObject(x.requestBody.reader().readText())
            seen += Seen(x.requestURI.path, x.requestHeaders.getFirst("Authorization"), body)
            try { reply(x, body) } catch (_: java.io.IOException) { /* the client left */ } finally { x.close() }
        }
        start()
    }
    val base = "http://127.0.0.1:${server.address.port}"

    override fun close() { server.stop(0); threads.shutdownNow() }
}

fun HttpExchange.answer(code: Int, body: Any) {
    val bytes = GSON.toJson(body).toByteArray()
    responseHeaders.add("Content-Type", "application/json")
    sendResponseHeaders(code, bytes.size.toLong())
    responseBody.write(bytes)
}

fun HttpExchange.stream(vararg deltas: Any, end: Boolean = true) {
    responseHeaders.add("Content-Type", "text/event-stream")
    sendResponseHeaders(200, 0)
    for (d in deltas) responseBody.write("data: ${GSON.toJson(mapOf("choices" to listOf(mapOf("delta" to d))))}\n\n".toByteArray())
    if (end) responseBody.write("data: [DONE]\n\n".toByteArray())
    responseBody.flush()
}

fun content(text: String) = mapOf("content" to text)
fun toolCall(id: String, name: String, args: Any, index: Int = 0) =
    mapOf("tool_calls" to listOf(mapOf("index" to index, "id" to id, "function" to mapOf("name" to name, "arguments" to (args as? String ?: GSON.toJson(args))))))

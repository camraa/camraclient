package fr.camra.jetbrains

import com.google.gson.Gson
import com.google.gson.GsonBuilder
import com.google.gson.JsonArray
import com.google.gson.JsonObject
import kotlin.coroutines.cancellation.CancellationException

// One turn of a conversation: asks the model, runs the tools it calls, until it answers without calling any.
// Same rules as vscode/lib/agent.js.

val GSON: Gson = GsonBuilder().create()   // escapes < > & and the line separators, so the result can be put in a script

private const val MAX_STEPS = 60
private const val MAX_CHARS = 600_000   // about 150,000 tokens, under the 200,000 context limit used by the desktop app
private const val KEEP_TOOLS = 6

class Function(var name: String = "", var arguments: String = "")
class Call(var id: String = "", var type: String = "function", var function: Function = Function())

/** A message as it is stored. [display]: what the user typed, without the files sent along. */
data class Message(
    var role: String = "", var content: String = "", var display: String? = null, var files: List<String>? = null, var model: String? = null,
    var tool_calls: List<Call>? = null, var tool_call_id: String? = null, var name: String? = null, var error: String? = null, var status: Int = 0,
)

class Conversation(var id: String = "", var title: String = "", var updatedAt: Long = 0, var messages: MutableList<Message> = mutableListOf()) {
    @Transient var autoEdit = false
}

private fun size(m: Message) = m.content.length + (m.tool_calls?.sumOf { it.function.name.length + it.function.arguments.length + 60 } ?: 0)

/** What the API accepts of the stored messages, without tool calls left unanswered by a stop. */
fun toApi(messages: List<Message>): List<Message> {
    val answered = messages.filter { it.role == "tool" }.mapNotNull { it.tool_call_id }.toSet()
    return messages.mapNotNull { m ->
        val calls = m.tool_calls?.filter { it.id in answered }?.ifEmpty { null }
        if (m.error != null || (m.role == "assistant" && calls == null && m.content.isEmpty())) null
        else Message(m.role, m.content, tool_calls = calls, tool_call_id = m.tool_call_id)
    }
}

/** Makes a long conversation fit: old tool results go first, then the oldest turns. */
fun fit(messages: List<Message>, max: Int = MAX_CHARS): List<Message> {
    val out = messages.map { it.copy() }.toMutableList()
    var total = out.sumOf(::size)
    for (m in out.filter { it.role == "tool" }.dropLast(KEEP_TOOLS)) {
        if (total <= max) break
        total -= size(m)
        m.content = "[old result removed to save space: call the tool again if needed]"
        total += size(m)
    }
    while (total > max) {
        val next = out.withIndex().firstOrNull { (i, m) -> i > 0 && m.role == "user" }?.index ?: break   // only the current turn is left
        val old = out.subList(0, next)
        total -= old.sumOf(::size)
        old.clear()
    }
    return out
}

private fun toJson(system: String, messages: List<Message>) = JsonArray().apply {
    add(json("role" to "system", "content" to system))
    for (m in messages) add(JsonObject().apply {
        addProperty("role", m.role)
        addProperty("content", m.content)
        m.tool_call_id?.let { addProperty("tool_call_id", it) }
        m.tool_calls?.let { add("tool_calls", GSON.toJsonTree(it)) }
    })
}

interface TurnEvents {
    fun text(s: String) {}
    fun reasoning(s: String) {}
    fun message(m: Message) {}
    fun tool(id: String) {}
}

suspend fun turn(api: Api, conv: Conversation, model: String, system: String, tools: Tools?, effort: String, on: TurnEvents) {
    fun add(m: Message) { conv.messages.add(m); on.message(m) }
    var definitions = tools?.let { Tools.DEFINITIONS }
    repeat(MAX_STEPS) {
        val written = StringBuffer()
        val answer = try {
            api.chat(model, toJson(system, fit(toApi(conv.messages))), definitions, effort, { written.append(it); on.text(it) }, on::reasoning)
        } catch (e: Exception) {
            if (definitions != null && e is ApiError && e.status == 400 && e.message.orEmpty().contains("tool", ignoreCase = true)) {   // model without tools
                definitions = null
                return@repeat
            }
            if (written.isNotEmpty()) add(Message("assistant", written.toString(), model = model))   // keep what was already on screen
            throw e
        }
        add(Message("assistant", answer.content, model = model, tool_calls = answer.toolCalls.map { Call(it.id, function = Function(it.name, it.args)) }.ifEmpty { null }))
        if (answer.toolCalls.isEmpty()) return
        for (c in answer.toolCalls) {
            on.tool(c.id)
            val result = tools?.execute(c.name, parseObject(c.args)) ?: "Error: no tool in this mode."
            add(Message("tool", result, tool_call_id = c.id, name = c.name))
        }
    }
    throw IllegalStateException("Stopped after $MAX_STEPS steps.")
}

private val FENCED = Regex("""^\s*(`{3,}|~{3,})[^\n]*\n([\s\S]*?)\n?\1\s*$""")

/** Code of an answer that should be only code: models often wrap it in a fence anyway. */
fun onlyCode(answer: String): String = FENCED.find(answer)?.groupValues?.get(2) ?: answer.trimStart('\n').trimEnd()

/** Cancellation is not an error to report. */
inline fun <T> catching(block: () -> T): Result<T> = try { Result.success(block()) } catch (e: CancellationException) { throw e } catch (e: Exception) { Result.failure(e) }

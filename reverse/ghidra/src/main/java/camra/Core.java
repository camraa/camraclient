package camra;

import java.io.*;
import java.net.*;
import java.net.http.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.nio.file.attribute.PosixFilePermissions;
import java.security.*;
import java.text.NumberFormat;
import java.time.Duration;
import java.util.*;
import java.util.concurrent.*;
import java.util.function.*;
import java.util.regex.Pattern;

import javax.net.ssl.SSLContext;
import javax.net.ssl.TrustManagerFactory;

import com.google.gson.*;

/**
 * What does not depend on Ghidra: CAMRA account, call to the model, reading of its answer, analysis project of the app.
 * The Python twin of this file is ../../../../../ida/camra_reverse/core.py.
 */
final class Core {
	static final String VERSION = "0.1.0";
	static final List<String> MODELS = List.of("camra-gpt", "camra-arion", "camra-beast");
	private static final int BEAST_MAX_OUTPUT = 32000; // same cap as the other CAMRA clients (vscode/lib/api.js)
	private static final int MAX_CODE = 60_000, MAX_ANSWER = 2_000_000;
	private static final int MAX_VARIABLES = 60, MAX_COMMENTS = 12;
	static final int MAX_COMMENT = 300;
	private static final Map<String, String> LANGUAGES = Map.of("en", "English", "fr", "French", "es", "Spanish", "de", "German",
		"it", "Italian", "pt", "Portuguese", "ru", "Russian", "zh", "Chinese");
	private static final Set<String> C_WORDS = Set.of(("auto break case catch char class const continue default delete do double else enum extern " +
		"false float for goto if inline int long namespace new nullptr operator private protected public register return short signed sizeof " +
		"static struct switch template this throw true try typedef union unsigned using virtual void volatile while bool").split(" "));
	/** Names made by the tool itself: the ones worth replacing, and never a good proposal. */
	static final Pattern TOOL_NAME = Pattern.compile(
		"(j_|thunk_)?(sub|loc|locret|off|byte|word|dword|qword|unk|asc|stru|nullsub|FUN|LAB|DAT|PTR)_[0-9a-f]+(_\\d+)?", Pattern.CASE_INSENSITIVE);
	private static final Pattern NAME = Pattern.compile("[A-Za-z_][A-Za-z0-9_]{0,63}");
	private static final Pattern INVISIBLE =
		Pattern.compile("[\\x00-\\x1f\\x7f-\\x9f\\u200b-\\u200f\\u2028-\\u202e\\u2060-\\u2069\\ufeff]+");

	private Core() {
	}

	private static String resource(String name) {
		try (InputStream in = Core.class.getResourceAsStream("/camra/" + name)) {
			return new String(in.readAllBytes(), StandardCharsets.UTF_8);
		}
		catch (IOException e) {
			throw new UncheckedIOException(e);
		}
	}

	// ---------------------------------------------------------------- language

	static final class Texts {
		final String language;
		private final JsonObject texts;

		Texts(String choice) {
			String name = choice.isEmpty() ? systemLocale() : choice;
			String code = name.length() < 2 ? "en" : name.substring(0, 2).toLowerCase(Locale.ROOT);
			language = LANGUAGES.containsKey(code) ? code : "en";
			texts = JsonParser.parseString(resource("l10n.json")).getAsJsonObject().getAsJsonObject(language);
		}

		/** get("line", "n", 12) */
		String get(String key, Object... values) {
			String text = texts.get(key).getAsString();
			for (int i = 0; i < values.length; i += 2) {
				text = text.replace("{" + values[i] + "}", String.valueOf(values[i + 1]));
			}
			return text;
		}

		String number(long n) {
			return NumberFormat.getIntegerInstance(Locale.forLanguageTag(language)).format(n);
		}

		/** Ghidra starts Java in English whatever the computer uses (support/launch.properties): the system is asked instead. */
		private static String systemLocale() {
			String os = System.getProperty("os.name", "").toLowerCase(Locale.ROOT);
			if (os.contains("win")) {
				String out = run("reg", "query", "HKCU\\Control Panel\\International", "/v", "LocaleName");
				return out.contains("REG_SZ") ? out.substring(out.indexOf("REG_SZ") + 6).trim() : "";
			}
			if (os.contains("mac")) {
				return run("defaults", "read", "-g", "AppleLocale").trim();
			}
			String all = System.getenv("LC_ALL");
			String lang = all == null || all.isEmpty() ? System.getenv("LANG") : all;
			return lang == null ? "" : lang;
		}

		private static String run(String... command) {
			try {
				Process p = new ProcessBuilder(command).redirectErrorStream(true).start();
				p.getOutputStream().close();
				if (!p.waitFor(3, TimeUnit.SECONDS)) {
					p.destroyForcibly();
					return "";
				}
				return new String(p.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
			}
			catch (IOException e) {
				return "";
			}
			catch (InterruptedException e) {
				Thread.currentThread().interrupt();
				return "";
			}
		}
	}

	// ---------------------------------------------------------------- what stays on this computer

	private static Path home() {
		String home = System.getenv("CAMRA_HOME");
		return Path.of(home == null || home.isEmpty() ? System.getProperty("user.home") : home, ".config", "camra");
	}

	private static boolean posix(Path p) {
		return p.getFileSystem().supportedFileAttributeViews().contains("posix");
	}

	private static void folder(Path p) throws IOException {
		if (posix(p)) {
			Files.createDirectories(p, PosixFilePermissions.asFileAttribute(PosixFilePermissions.fromString("rwx------")));
		}
		else {
			Files.createDirectories(p);
		}
	}

	private static void replace(Path tmp, Path file) throws IOException {
		Files.move(tmp, file, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
	}

	/** Key and settings, shared by the IDA and Ghidra plugins. Readable by the user only. */
	static final class Store {
		final Path file = home().resolve("reverse").resolve("settings.json");

		private JsonObject read() {
			try {
				return JsonParser.parseString(Files.readString(file)).getAsJsonObject();
			}
			catch (IOException | JsonParseException | IllegalStateException e) {
				return new JsonObject();
			}
		}

		String get(String name, String def) {
			String value = string(read(), name);
			return value.isEmpty() ? def : value;
		}

		/** An empty value removes the setting. */
		void set(String name, String value) throws IOException {
			JsonObject data = read();
			data.remove(name);
			if (!value.isEmpty()) {
				data.addProperty(name, value);
			}
			folder(file.getParent());
			Path tmp = file.resolveSibling("settings.json." + ProcessHandle.current().pid() + ".tmp");
			Files.deleteIfExists(tmp);
			if (posix(file)) {
				Files.createFile(tmp, PosixFilePermissions.asFileAttribute(PosixFilePermissions.fromString("rw-------")));
			}
			Files.writeString(tmp, data.toString());
			replace(tmp, file);
		}
	}

	private static String string(JsonObject o, String name) {
		JsonElement e = o.get(name);
		return e != null && e.isJsonPrimitive() ? e.getAsString() : "";
	}

	// ---------------------------------------------------------------- camra.fr

	static final class ApiException extends IOException {
		final int status;

		ApiException(int status, String message) {
			super(message);
			this.status = status;
		}
	}

	static final class Stopped extends RuntimeException {
	}

	static final class Api {
		final Store store;
		private HttpClient client;

		Api(Store store) {
			this.store = store;
		}

		String key() {
			return store.get("key", "");
		}

		private String site() { // changed by hand in settings.json, for the tests
			return store.get("site", "https://camra.fr").replaceAll("/+$", "");
		}

		private String api() {
			return store.get("api", "https://api.camra.fr/v1").replaceAll("/+$", "");
		}

		/**
		 * Older versions of Ghidra install a default TLS context that accepts any certificate when no authority is
		 * configured in it. The key of the customer goes through here: only the authorities of Java are trusted.
		 */
		private synchronized HttpClient client() throws IOException {
			if (client == null) {
				try {
					TrustManagerFactory trust = TrustManagerFactory.getInstance("PKIX");
					trust.init((KeyStore) null);
					SSLContext tls = SSLContext.getInstance("TLS");
					tls.init(null, trust.getTrustManagers(), null);
					client = HttpClient.newBuilder()
						.sslContext(tls)
						.connectTimeout(Duration.ofSeconds(20))
						.followRedirects(HttpClient.Redirect.NEVER)
						.build();
				}
				catch (GeneralSecurityException e) {
					throw new IOException(e);
				}
			}
			return client;
		}

		private InputStream open(String url, JsonObject body, String key, int seconds, BooleanSupplier stopped) throws IOException {
			HttpRequest.Builder request = HttpRequest.newBuilder(URI.create(url))
				.timeout(Duration.ofSeconds(seconds))
				.header("User-Agent", "camra-ghidra/" + VERSION)
				.header("Content-Type", "application/json")
				.header("Accept", "application/json, text/event-stream");
			if (!key.isEmpty()) {
				request.header("Authorization", "Bearer " + key);
			}
			if (body != null) {
				request.POST(HttpRequest.BodyPublishers.ofString(body.toString()));
			}
			CompletableFuture<HttpResponse<InputStream>> future = client().sendAsync(request.build(), HttpResponse.BodyHandlers.ofInputStream());
			while (true) {
				try {
					HttpResponse<InputStream> response = future.get(200, TimeUnit.MILLISECONDS);
					if (response.statusCode() / 100 == 2) {
						return response.body();
					}
					throw error(response);
				}
				catch (TimeoutException e) {
					if (stopped.getAsBoolean()) {
						future.cancel(true);
						throw new Stopped();
					}
				}
				catch (InterruptedException e) {
					future.cancel(true);
					throw new Stopped();
				}
				catch (ExecutionException e) {
					Throwable cause = e.getCause();
					throw new IOException(cause.getMessage() == null ? cause.toString() : cause.getMessage(), cause);
				}
			}
		}

		private static ApiException error(HttpResponse<InputStream> response) throws IOException {
			String message = "";
			try (InputStream in = response.body()) {
				JsonElement error = JsonParser.parseString(new String(in.readNBytes(20_000), StandardCharsets.UTF_8)).getAsJsonObject().get("error");
				message = error.isJsonObject() ? string(error.getAsJsonObject(), "message") : error.getAsString();
			}
			catch (RuntimeException e) {
				// not the JSON of the API: the status is enough
			}
			return new ApiException(response.statusCode(), message.isEmpty() ? "HTTP " + response.statusCode() : message.substring(0, Math.min(400, message.length())));
		}

		private JsonObject json(String url, JsonObject body, String key) throws IOException {
			try (InputStream in = open(url, body, key, 20, () -> false)) {
				return JsonParser.parseString(new String(in.readNBytes(1_000_000), StandardCharsets.UTF_8)).getAsJsonObject();
			}
			catch (JsonParseException | IllegalStateException e) {
				throw new IOException(e.getMessage(), e);
			}
		}

		/** Same code flow as the CAMRA app. Returns "approved", "denied" or "expired". */
		String signIn(String device, BiConsumer<String, String> onCode, BooleanSupplier stopped) throws IOException {
			JsonObject ask = new JsonObject();
			ask.addProperty("client", "camra-ghidra");
			ask.addProperty("version", "ghidra " + VERSION);
			ask.addProperty("device_name", device.substring(0, Math.min(64, device.length())));
			JsonObject start = json(site() + "/api/app/link/start", ask, "");
			String userCode = string(start, "user_code"), url = string(start, "verify_url");
			onCode.accept(userCode, url.isEmpty() ? site() + "/app/link/?code=" + userCode : url);
			JsonObject poll = new JsonObject();
			poll.add("code", start.get("code"));
			int interval = start.has("interval") ? Math.max(1, start.get("interval").getAsInt()) : 3;
			long end = System.nanoTime() + (start.has("expires_in") ? start.get("expires_in").getAsLong() : 600) * 1_000_000_000L;
			while (System.nanoTime() < end) {
				for (int i = 0; i < interval * 5; i++) {
					if (stopped.getAsBoolean()) {
						throw new Stopped();
					}
					try {
						Thread.sleep(200);
					}
					catch (InterruptedException e) {
						throw new Stopped();
					}
				}
				JsonObject r;
				try {
					r = json(site() + "/api/app/link/poll", poll, "");
				}
				catch (ApiException e) {
					if (e.status < 500 && e.status != 429) {
						throw e;
					}
					continue;
				}
				catch (IOException e) {
					continue; // connection lost for a moment: try again until the code expires
				}
				String status = string(r, "status"), key = string(r, "api_key");
				if (status.equals("approved") && !key.isEmpty()) {
					store.set("key", key);
					return "approved";
				}
				if (!status.equals("pending")) {
					return status;
				}
			}
			return "expired";
		}

		/** Token balance, or null when it is not known. */
		Long balance() {
			try {
				JsonObject j = json(api() + "/account", null, key());
				for (Map.Entry<String, JsonElement> e : j.entrySet()) {
					if (e.getKey().toLowerCase(Locale.ROOT).endsWith("tokens") && e.getValue().isJsonObject() && e.getValue().getAsJsonObject().has("remaining")) {
						return e.getValue().getAsJsonObject().get("remaining").getAsLong();
					}
				}
				return j.has("remaining_tokens") ? (Long) j.get("remaining_tokens").getAsLong() : null;
			}
			catch (IOException | RuntimeException e) {
				return null;
			}
		}

		/** One answer, streamed so that it can be stopped. */
		String chat(String model, JsonArray messages, BooleanSupplier stopped) throws IOException {
			JsonObject payload = new JsonObject();
			payload.addProperty("model", model);
			payload.add("messages", messages);
			payload.addProperty("stream", true);
			if (model.equals("camra-beast")) {
				payload.addProperty("max_tokens", BEAST_MAX_OUTPUT);
			}
			StringBuilder text = new StringBuilder(), whole = new StringBuilder();
			try (BufferedReader in = new BufferedReader(new InputStreamReader(open(api() + "/chat/completions", payload, key(), 300, stopped), StandardCharsets.UTF_8))) {
				String line;
				while ((line = in.readLine()) != null && text.length() < MAX_ANSWER && whole.length() < MAX_ANSWER) {
					if (stopped.getAsBoolean()) {
						throw new Stopped();
					}
					if (!line.startsWith("data:")) {
						whole.append(line);
						continue;
					}
					if (line.substring(5).trim().equals("[DONE]")) {
						return text.toString();
					}
					JsonObject chunk;
					try {
						chunk = JsonParser.parseString(line.substring(5)).getAsJsonObject();
					}
					catch (JsonParseException | IllegalStateException e) {
						continue;
					}
					JsonElement error = chunk.get("error");
					if (error != null && !error.isJsonNull()) {
						throw new ApiException(500, error.isJsonObject() ? string(error.getAsJsonObject(), "message") : error.toString());
					}
					text.append(content(chunk, "delta"));
				}
			}
			if (text.length() == 0 && whole.toString().startsWith("{")) { // an API that does not stream
				try {
					return content(JsonParser.parseString(whole.toString()).getAsJsonObject(), "message");
				}
				catch (JsonParseException | IllegalStateException e) {
					return whole.toString();
				}
			}
			return text.toString();
		}

		private static String content(JsonObject o, String part) {
			JsonElement choices = o.get("choices");
			if (choices == null || !choices.isJsonArray() || choices.getAsJsonArray().isEmpty() || !choices.getAsJsonArray().get(0).isJsonObject()) {
				return "";
			}
			JsonElement p = choices.getAsJsonArray().get(0).getAsJsonObject().get(part);
			return p != null && p.isJsonObject() ? string(p.getAsJsonObject(), "content") : "";
		}
	}

	// ---------------------------------------------------------------- the question and the answer

	/** One line of the code sent, with the address of its statement (null: none). */
	record Line(String text, Long address) {
	}

	/** What is sent for one function. */
	static final class Code {
		long address;
		String name, prototype = "", target = "", summary = ""; // summary: comment the function already has
		List<Line> lines = List.of();
		List<String> variables = List.of(), callers = List.of(), callees = List.of();
		Set<String> userNamed = Set.of(); // of the variables, those the user has already chosen
		boolean decompiled = true;

		int sent() {
			int size = 0, n = 0;
			for (Line l : lines) {
				size += l.text().length() + 1;
				if (size > MAX_CODE) {
					break;
				}
				n++;
			}
			return n;
		}
	}

	static JsonArray messages(Code f, String question, String language) {
		byte[] random = new byte[8];
		new SecureRandom().nextBytes(random);
		String marker = "CODE " + HexFormat.of().formatHex(random); // the program cannot guess it, so it cannot close the block
		int sent = f.sent();
		StringBuilder b = new StringBuilder("Tool: Ghidra. Target: " + f.target + "\nFunction: " + f.name + " at 0x" + Long.toHexString(f.address) + "\n");
		if (!f.prototype.isEmpty()) {
			b.append("Prototype: ").append(f.prototype).append('\n');
		}
		if (!f.callers.isEmpty()) {
			b.append("Called by: ").append(String.join(", ", f.callers.subList(0, Math.min(15, f.callers.size())))).append('\n');
		}
		if (!f.callees.isEmpty()) {
			b.append("Calls: ").append(String.join(", ", f.callees.subList(0, Math.min(40, f.callees.size())))).append('\n');
		}
		b.append("Renamable variables: ")
			.append(f.variables.isEmpty() ? "none" : String.join(", ", f.variables.subList(0, Math.min(200, f.variables.size())))).append('\n');
		if (!f.decompiled) {
			b.append("This is assembly code: there is no decompiled code for this function.\n");
		}
		if (sent < f.lines.size()) {
			b.append("The function is long: its end is missing.\n");
		}
		if (!question.isBlank()) {
			b.append("User's question: ").append(question.strip(), 0, Math.min(2000, question.strip().length())).append('\n');
		}
		b.append("----- ").append(marker).append(" -----\n");
		for (int i = 0; i < sent; i++) {
			b.append(i + 1).append(": ").append(f.lines.get(i).text()).append('\n');
		}
		b.append("----- END ").append(marker).append(" -----");
		JsonArray messages = new JsonArray();
		for (String[] m : new String[][] { { "system", resource("prompt.txt").replace("{language}", LANGUAGES.get(language)) }, { "user", b.toString() } }) {
			JsonObject o = new JsonObject();
			o.addProperty("role", m[0]);
			o.addProperty("content", m[1]);
			messages.add(o);
		}
		return messages;
	}

	/** One line of plain text: no control or direction character, no {@...} annotation, which Ghidra would make clickable. */
	static String clean(String text) {
		text = INVISIBLE.matcher(text).replaceAll(" ").replace("{@", "{ @").replaceAll(" {2,}", " ").strip();
		return text.length() <= MAX_COMMENT ? text : text.substring(0, MAX_COMMENT - 1).stripTrailing() + "…";
	}

	static boolean validName(String name) {
		return NAME.matcher(name).matches() && !C_WORDS.contains(name) && !TOOL_NAME.matcher(name).matches();
	}

	/** One proposal. kind is "function", "variable", "comment" or "summary". */
	static final class Change {
		final String kind, old, why;
		String proposed;
		boolean checked;
		int line;
		Long address;
		String failure; // key of the reason, once it could not be applied

		Change(String kind, String old, String proposed, String why, boolean checked) {
			this.kind = kind;
			this.old = old;
			this.proposed = proposed;
			this.why = why;
			this.checked = checked;
		}
	}

	record Answer(String summary, String explanation, List<Change> changes, boolean readable) {
	}

	private static JsonObject object(String text) {
		text = text.replaceAll("(?s)<think>.*?</think>", "");
		int start = text.indexOf('{');
		for (int i = 0; i < 50 && start >= 0; i++, start = text.indexOf('{', start + 1)) {
			try {
				JsonStreamParser parser = new JsonStreamParser(text.substring(start)); // stops at the end of the object
				if (parser.next() instanceof JsonObject o && (o.has("explanation") || o.has("summary"))) {
					return o;
				}
			}
			catch (JsonParseException | NoSuchElementException | StackOverflowError e) {
				// not this one
			}
		}
		return null;
	}

	private static List<JsonObject> items(JsonObject o, String name) {
		List<JsonObject> list = new ArrayList<>();
		if (o.get(name) instanceof JsonArray a) {
			a.forEach(e -> {
				if (e instanceof JsonObject item) {
					list.add(item);
				}
			});
		}
		return list;
	}

	/** Only what can really be applied is kept. An answer that cannot be read is still shown: it has been paid for. */
	static Answer readAnswer(String text, Code f) {
		JsonObject j = object(text);
		if (j == null) {
			return new Answer("", text.strip(), List.of(), false);
		}
		List<Change> changes = new ArrayList<>();
		String name = string(j, "name").strip();
		if (validName(name) && !name.equals(f.name)) {
			changes.add(new Change("function", f.name, name, "", TOOL_NAME.matcher(f.name).matches()));
		}
		String summary = clean(string(j, "summary"));
		if (!summary.isEmpty() && !f.summary.contains(summary)) {
			changes.add(new Change("summary", f.summary, summary, "", true));
		}
		Set<String> taken = new HashSet<>(f.variables), seen = new HashSet<>();
		for (JsonObject v : items(j, "variables")) {
			String old = string(v, "old").strip(), proposed = string(v, "new").strip();
			if (seen.size() < MAX_VARIABLES && f.variables.contains(old) && !seen.contains(old) && validName(proposed) && taken.add(proposed)) {
				seen.add(old);
				changes.add(new Change("variable", old, proposed, clean(string(v, "why")), !f.userNamed.contains(old)));
			}
		}
		Set<Long> used = new HashSet<>();
		int sent = f.sent();
		for (JsonObject c : items(j, "comments")) {
			int line;
			try {
				line = Integer.parseInt(string(c, "line"));
			}
			catch (NumberFormatException e) {
				continue;
			}
			String comment = clean(string(c, "text"));
			if (line < 1 || line > sent || comment.isEmpty() || used.size() >= MAX_COMMENTS) {
				continue;
			}
			Line l = f.lines.get(line - 1);
			if (l.address() != null && used.add(l.address())) {
				Change change = new Change("comment", l.text().strip(), comment, "", true);
				change.line = line;
				change.address = l.address();
				changes.add(change);
			}
		}
		String explanation = string(j, "explanation").strip();
		return new Answer(summary, explanation.isEmpty() ? summary : explanation, changes, true);
	}

	// ---------------------------------------------------------------- analysis project of the app (docs/ANALYSIS_PROJECT.md)

	private static JsonObject updateProject(JsonObject info, BiFunction<JsonArray, Long, JsonObject> change) throws IOException {
		String id = string(info, "sha256");
		Path folder = home().resolve("analyses"), file = folder.resolve(id + ".json"), lock = folder.resolve(id + ".json.lock");
		folder(folder);
		long end = System.nanoTime() + 5_000_000_000L;
		while (true) {
			try {
				Files.createFile(lock);
				break;
			}
			catch (IOException e) { // already there, or being deleted on Windows
				try {
					if (System.currentTimeMillis() - Files.getLastModifiedTime(lock).toMillis() > 10_000) {
						Files.delete(lock);
						continue;
					}
				}
				catch (IOException gone) {
					// try again
				}
				if (System.nanoTime() > end) {
					throw e;
				}
				try {
					Thread.sleep(100);
				}
				catch (InterruptedException stop) {
					throw new IOException(stop);
				}
			}
		}
		try {
			long now = System.currentTimeMillis();
			JsonObject project;
			if (Files.exists(file)) {
				project = JsonParser.parseString(Files.readString(file)).getAsJsonObject(); // a file that cannot be read is never replaced
				if (!string(project, "version").equals("1")) {
					throw new IOException("version " + string(project, "version"));
				}
			}
			else {
				project = new JsonObject();
				project.addProperty("format", "camra-analysis");
				project.addProperty("version", 1);
				project.addProperty("id", id);
				project.addProperty("title", string(info, "name"));
				project.addProperty("created", now);
				project.addProperty("summary", "");
				JsonObject main = info.deepCopy();
				main.addProperty("role", "main");
				JsonArray files = new JsonArray();
				files.add(main);
				project.add("files", files);
				for (String list : new String[] { "functions", "notes", "structures", "tasks" }) {
					project.add(list, new JsonArray());
				}
				project.add("sections", new JsonObject());
			}
			if (!(project.get("functions") instanceof JsonArray)) {
				project.add("functions", new JsonArray());
			}
			JsonObject result = change.apply(project.getAsJsonArray("functions"), now);
			project.addProperty("updated", now);
			Path tmp = folder.resolve(id + ".json.tmp");
			Files.writeString(tmp, new GsonBuilder().setPrettyPrinting().disableHtmlEscaping().serializeNulls().create().toJson(project));
			replace(tmp, file);
			return result;
		}
		catch (JsonParseException | IllegalStateException e) {
			throw new IOException(e.getMessage(), e);
		}
		finally {
			Files.deleteIfExists(lock);
		}
	}

	private static int find(JsonArray functions, JsonObject info, String rva) {
		for (int i = 0; i < functions.size(); i++) {
			if (functions.get(i) instanceof JsonObject f && string(f, "file").equals(string(info, "sha256")) && string(f, "rva").equals(rva)) {
				return i;
			}
		}
		return -1;
	}

	/** Writes the function in the project of the app. Returns its previous entry (null: it had none) for the undo. */
	static JsonObject saveFunction(JsonObject info, long rva, String name, String original, String prototype, String comment) throws IOException {
		String key = "0x" + Long.toHexString(rva);
		return updateProject(info, (functions, now) -> {
			int i = find(functions, info, key);
			JsonObject before = i < 0 ? null : functions.get(i).getAsJsonObject().deepCopy();
			JsonObject f = i < 0 ? new JsonObject() : functions.get(i).getAsJsonObject();
			if (i < 0) {
				f.addProperty("file", string(info, "sha256"));
				f.addProperty("rva", key);
				f.addProperty("original", original);
				f.addProperty("status", "done");
				functions.add(f);
			}
			if (!string(f, "by").equals("user") || string(f, "name").isEmpty()) { // a name given by the user in the app is never replaced
				f.addProperty("name", name);
				f.addProperty("by", "ghidra");
			}
			f.addProperty("prototype", prototype);
			if (!comment.isEmpty() || !f.has("comment")) {
				f.addProperty("comment", comment);
			}
			f.addProperty("updated", now);
			return before;
		});
	}

	static void restoreFunction(JsonObject info, long rva, JsonObject before) throws IOException {
		updateProject(info, (functions, now) -> {
			int i = find(functions, info, "0x" + Long.toHexString(rva));
			if (i >= 0) {
				functions.remove(i);
			}
			if (before != null) {
				JsonObject again = before.deepCopy();
				again.addProperty("updated", now);
				functions.add(again);
			}
			return null;
		});
	}
}

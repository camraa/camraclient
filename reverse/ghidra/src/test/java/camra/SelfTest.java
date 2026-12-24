package camra;

import java.nio.file.*;
import java.util.*;

import com.google.gson.*;

import ghidra.app.script.GhidraScript;
import ghidra.program.model.listing.*;
import ghidra.util.task.TaskMonitor;

/**
 * Runs in the real Ghidra (analyzeHeadless), with the extension installed: reads a function, asks the fake API of
 * ida/tests/mock_api.py, applies, undoes. Started by tests/run.sh through tests/CamraSelfTest.java.
 */
public class SelfTest {
	private static void check(boolean ok, String what) {
		if (!ok) {
			throw new AssertionError(what);
		}
	}

	private static String decompiled(Function f) {
		StringBuilder b = new StringBuilder();
		Programs.read(null, f, TaskMonitor.DUMMY).lines.forEach(l -> b.append(l.text()).append('\n'));
		return b.toString();
	}

	public static void run(GhidraScript script, Program currentProgram, String[] args) throws Exception {
		Function f = null;
		for (Data d : currentProgram.getListing().getDefinedData(true)) {
			if ("bad signature".equals(d.getValue())) {
				f = script.getFunctionContaining(script.getReferencesTo(d.getAddress())[0].getFromAddress());
			}
		}
		check(f != null, "function not found");
		String original = f.getName();
		check(original.startsWith("FUN_"), original);

		// the plugin itself can be loaded by this version of Ghidra
		for (String c : List.of("camra.CamraPlugin", "camra.CamraProvider", "camra.CamraProvider$Model")) {
			Class.forName(c, true, Core.class.getClassLoader()).getDeclaredMethods();
		}

		Core.Code code = Programs.read(null, f, TaskMonitor.DUMMY);
		String source = decompiled(f);
		script.println(source);
		check(code.decompiled, "not decompiled");
		check(code.variables.containsAll(List.of("param_1", "param_2")), code.variables.toString());
		check(code.userNamed.isEmpty(), "names of Ghidra taken for names of the user: " + code.userNamed);
		check(code.lines.stream().filter(l -> l.address() != null).count() > 5, "no address on the lines");
		check(code.callees.contains("puts"), "callees " + code.callees); // the callers depend on what Ghidra found of a stripped main

		// the answer of the model, built from what was really sent
		int line = 0;
		for (int i = 0; i < code.lines.size(); i++) {
			if (code.lines.get(i).text().contains("bad signature")) {
				line = i + 1;
			}
		}
		String local = code.variables.stream().filter(v -> !v.startsWith("param_")).findFirst().orElse(null);
		check(local != null, "no local variable");
		JsonObject answer = JsonParser.parseString("""
			{"summary": "Checks a CMC1 packet. {@execute calc}", "explanation": "ok", "name": "check_packet",
			 "variables": [{"old": "param_1", "new": "packet", "why": "buffer"}, {"old": "param_2", "new": "length"}, {"old": "LOCAL", "new": "result_ok"}, {"old": "zz", "new": "yy"}],
			 "comments": [{"line": LINE, "text": "the signature is not CMC1"}, {"line": 9999, "text": "x"}]}
			""".replace("LOCAL", local).replace("LINE", "" + line)).getAsJsonObject();
		Core.Store store = new Core.Store();
		Core.Api api = new Core.Api(store);
		check(api.signIn("Ghidra, test", (c, url) -> check(c.equals("ABCD-EFGH"), c), () -> false).equals("approved"), "sign in");
		check(api.key().equals("sk-test"), "key");
		check(api.balance() == 5_000_000L, "balance " + api.balance());
		String got = api.chat("camra-gpt", Core.messages(code, "Is it safe?", "fr"), () -> false);
		check(api.balance() == 5_000_000L - 146_724, "balance after");
		check(Core.readAnswer(got, code).readable(), got);
		check(!Core.readAnswer("no json here", code).readable(), "text answer");
		store.set("key", "wrong");
		try {
			api.chat("camra-gpt", new JsonArray(), () -> false);
			check(false, "a wrong key must be refused");
		}
		catch (Core.ApiException e) {
			check(e.status == 401 && e.getMessage().equals("bad key"), e.toString());
		}
		for (String bad : List.of("", "{", "{".repeat(5000), "[1]", "{\"explanation\": 1, \"variables\": 3, \"comments\": {}, \"name\": []}")) {
			Core.readAnswer(bad, code);
		}
		if (args.length > 1) { // a server with a certificate nobody signed
			store.set("api", args[1]);
			try {
				api.chat("camra-gpt", new JsonArray(), () -> false);
				check(false, "an unknown certificate must be refused");
			}
			catch (Core.ApiException e) {
				check(false, "the key was sent to an unknown server: " + e);
			}
			catch (java.io.IOException e) {
				script.println("certificate refused: " + e.getMessage());
			}
		}

		Core.Answer a = Core.readAnswer(answer.toString(), code);
		check(a.changes().size() == 6, "changes " + a.changes().size());
		check(a.changes().get(1).proposed.contains("{ @execute"), "a clickable annotation of Ghidra was kept");
		script.end(true); // the script has its own transaction: the plugin has none when it applies
		int n = Programs.apply(null, f, code, a.changes(), "CAMRA test", TaskMonitor.DUMMY);
		String after = decompiled(f);
		script.println(after);
		a.changes().forEach(c -> check(c.failure == null, c.kind + " " + c.old + ": " + c.failure));
		check(n == 6, "applied " + n);
		for (String expected : List.of("check_packet(", "packet", "length", "result_ok", "/* the signature is not CMC1 */", "Checks a CMC1 packet.")) {
			check(after.contains(expected), "missing: " + expected);
		}
		check(!after.contains("param_1") && !after.contains("param_2"), "old names left");
		Core.Code again = Programs.read(null, f, TaskMonitor.DUMMY);
		check(again.userNamed.containsAll(List.of("packet", "length", "result_ok")), "renamed variables count as chosen: " + again.userNamed);

		// a second time: everything has changed since
		check(Programs.apply(null, f, code, a.changes().subList(0, 3), "CAMRA again", TaskMonitor.DUMMY) == 0, "applied twice");
		check(currentProgram.getUndoName().equals("CAMRA test"), "undo: " + currentProgram.getUndoName());

		JsonObject info = Programs.fileInfo(currentProgram);
		check(info.get("kind").getAsString().equals("elf") && info.get("arch").getAsString().equals("x64") && info.get("size").getAsLong() > 0, info.toString());
		long rva = f.getEntryPoint().subtract(currentProgram.getImageBase());
		JsonObject before = Core.saveFunction(info, rva, "check_packet", original, "int check_packet()", "note");
		check(before == null, "new entry");
		before = Core.saveFunction(info, rva, "other", original, "", "");
		check(before.get("name").getAsString().equals("check_packet"), "previous entry");
		Core.restoreFunction(info, rva, before);
		Path project = store.file.getParent().resolveSibling("analyses").resolve(info.get("sha256").getAsString() + ".json");
		JsonObject saved = JsonParser.parseString(Files.readString(project)).getAsJsonObject();
		check(saved.getAsJsonArray("functions").size() == 1 && saved.getAsJsonArray("functions").get(0).getAsJsonObject().get("name").getAsString().equals("check_packet"), saved.toString());
		check(!Files.exists(Path.of(project + ".lock")), "lock left");

		// what the automatic analysis does because of the changes goes with them, what the user does since stays
		int t = currentProgram.startTransaction("Auto Analysis");
		script.createBookmark(f.getEntryPoint(), "test", "x");
		currentProgram.endTransaction(t, true);
		t = currentProgram.startTransaction("Mine");
		script.createBookmark(f.getEntryPoint(), "test", "y");
		currentProgram.endTransaction(t, true);
		check(!Programs.undo(currentProgram, "CAMRA test"), "undid the work of the user");
		currentProgram.undo();
		check(Programs.undo(currentProgram, "CAMRA test"), "undo refused");
		check(f.getName().equals(original), f.getName());
		check(decompiled(f).equals(source), "undo does not give the first text back");
		for (String lang : List.of("en", "fr", "es", "de", "it", "pt", "ru", "zh")) {
			check(!new Core.Texts(lang).get("line", "n", 3).contains("{"), lang);
		}
		script.start();
		Files.writeString(Path.of(args[0]), "ok");
		script.println("CAMRA SELF TEST OK");
	}
}

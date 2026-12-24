package camra;

import java.io.File;
import java.io.IOException;
import java.util.*;

import com.google.gson.JsonObject;

import ghidra.app.decompiler.*;
import ghidra.app.decompiler.component.DecompilerUtils;
import ghidra.app.plugin.core.decompile.actions.AbstractDecompilerAction;
import ghidra.framework.plugintool.ServiceProvider;
import ghidra.program.model.address.Address;
import ghidra.program.model.lang.Language;
import ghidra.program.model.listing.*;
import ghidra.program.model.pcode.*;
import ghidra.program.model.pcode.HighFunctionDBUtil.ReturnCommitOption;
import ghidra.program.model.symbol.*;
import ghidra.util.exception.*;
import ghidra.util.task.TaskMonitor;

/** Reads a function of the program and applies the changes the user has checked. */
final class Programs {
	private static final int SECONDS = 60;

	private Programs() {
	}

	/** Only to reach a protected method: are the parameters of the decompiler still unknown to the program? */
	private abstract static class Commit extends AbstractDecompilerAction {
		private Commit() {
			super("");
		}

		static boolean needed(HighSymbol symbol, HighFunction function) {
			return checkFullCommit(symbol, function);
		}
	}

	private static DecompileResults decompile(ServiceProvider tool, Function function, TaskMonitor monitor) {
		DecompInterface decompiler = new DecompInterface();
		try {
			decompiler.setOptions(DecompilerUtils.getDecompileOptions(tool, function.getProgram()));
			if (!decompiler.openProgram(function.getProgram())) {
				return null;
			}
			DecompileResults results = decompiler.decompileFunction(function, SECONDS, monitor);
			return results.decompileCompleted() && results.getHighFunction() != null && results.getCCodeMarkup() != null ? results : null;
		}
		finally {
			decompiler.dispose();
		}
	}

	private static Map<String, HighSymbol> variables(HighFunction function) {
		Map<String, HighSymbol> found = new LinkedHashMap<>();
		for (Iterator<HighSymbol> it = function.getLocalSymbolMap().getSymbols(); it.hasNext();) {
			HighSymbol s = it.next();
			if (s.getName() != null && !s.isThisPointer() && !s.isHiddenReturn() && !s.isGlobal()) {
				found.putIfAbsent(s.getName(), s);
			}
		}
		return found;
	}

	private static List<String> names(Set<Function> functions) {
		return functions.stream().map(Function::getName).distinct().sorted().toList();
	}

	static Core.Code read(ServiceProvider tool, Function function, TaskMonitor monitor) {
		Program program = function.getProgram();
		Core.Code f = new Core.Code();
		f.address = function.getEntryPoint().getOffset();
		f.name = function.getName();
		f.prototype = function.getPrototypeString(true, false);
		f.summary = function.getComment() == null ? "" : function.getComment();
		f.target = program.getExecutableFormat() + ", " + program.getLanguageID() + ", " + program.getCompilerSpec().getCompilerSpecID();
		f.callers = names(function.getCallingFunctions(monitor));
		f.callees = names(function.getCalledFunctions(monitor));
		f.lines = new ArrayList<>();
		DecompileResults results = decompile(tool, function, monitor);
		f.decompiled = results != null;
		if (results == null) {
			for (Instruction i : program.getListing().getInstructions(function.getBody(), true)) {
				f.lines.add(new Core.Line(i.toString(), i.getAddress().getOffset()));
			}
			return f;
		}
		f.variables = new ArrayList<>();
		f.userNamed = new HashSet<>();
		variables(results.getHighFunction()).forEach((name, symbol) -> {
			f.variables.add(name);
			if (symbol.isNameLocked()) {
				f.userNamed.add(name);
			}
		});
		for (ClangLine line : DecompilerUtils.toLines(results.getCCodeMarkup())) {
			StringBuilder text = new StringBuilder(line.getIndentString());
			Address address = null; // the last one: Ghidra prints a comment before the statement that ends at its address or after
			for (ClangToken token : line.getAllTokens()) {
				text.append(token.getText());
				Address a = token.getMaxAddress();
				if (a != null && function.getBody().contains(a) && (address == null || a.compareTo(address) > 0)) {
					address = a;
				}
			}
			f.lines.add(new Core.Line(text.toString(), address == null ? null : address.getOffset()));
		}
		return f;
	}

	/** Applies the checked changes in one transaction: one Undo of Ghidra takes them all back. Returns how many were applied. */
	static int apply(ServiceProvider tool, Function function, Core.Code read, List<Core.Change> changes, String title, TaskMonitor monitor) {
		Program program = function.getProgram();
		boolean renames = changes.stream().anyMatch(c -> c.kind.equals("variable"));
		DecompileResults results = renames ? decompile(tool, function, monitor) : null;
		Map<String, HighSymbol> variables = results == null ? Map.of() : variables(results.getHighFunction());
		Set<String> names = new HashSet<>(variables.keySet());
		int done = 0;
		int transaction = program.startTransaction(title);
		try {
			for (Core.Change change : changes) {
				try {
					change.failure = apply(change, function, read, variables, names);
				}
				catch (DuplicateNameException e) {
					change.failure = "bad.taken";
				}
				catch (InvalidInputException | RuntimeException e) {
					change.failure = "bad.refused";
				}
				if (change.failure == null) {
					done++;
				}
			}
		}
		finally {
			program.endTransaction(transaction, done > 0);
		}
		return done;
	}

	/** null, or the key of the reason why it was not applied */
	private static String apply(Core.Change change, Function function, Core.Code read, Map<String, HighSymbol> variables, Set<String> names)
			throws DuplicateNameException, InvalidInputException {
		Program program = function.getProgram();
		String proposed = change.proposed.strip();
		if (change.kind.equals("function")) {
			if (!Core.validName(proposed)) {
				return "bad.name";
			}
			if (!function.getName().equals(change.old)) {
				return "bad.changed";
			}
			SymbolTable symbols = program.getSymbolTable();
			if (!symbols.getGlobalSymbols(proposed).isEmpty() || !symbols.getSymbols(proposed, function.getParentNamespace()).isEmpty()) {
				return "bad.taken";
			}
			function.setName(proposed, SourceType.USER_DEFINED);
			return null;
		}
		if (change.kind.equals("variable")) {
			if (!Core.validName(proposed)) {
				return "bad.name";
			}
			HighSymbol symbol = variables.get(change.old);
			if (symbol == null) {
				return "bad.changed";
			}
			if (!names.add(proposed)) {
				return "bad.taken";
			}
			HighFunction high = symbol.getHighFunction();
			if (Commit.needed(symbol, high)) { // as the Rename Variable action of Ghidra does
				HighFunctionDBUtil.commitParamsToDatabase(high, false, ReturnCommitOption.NO_COMMIT, function.getSignatureSource());
			}
			HighFunctionDBUtil.updateDBVariable(symbol, proposed, null, SourceType.USER_DEFINED);
			return null;
		}
		String text = Core.clean(proposed);
		if (text.isEmpty()) {
			return "bad.name";
		}
		if (change.kind.equals("summary")) {
			String before = function.getComment() == null ? "" : function.getComment();
			if (!before.equals(read.summary)) {
				return "bad.changed";
			}
			function.setComment(before.isEmpty() ? text : before + "\n" + text); // what the user wrote stays
			return null;
		}
		Address address = function.getEntryPoint().getNewAddress(change.address);
		CodeUnit unit = program.getListing().getCodeUnitContaining(address);
		if (unit == null) {
			return "bad.changed";
		}
		String before = unit.getComment(CommentType.PRE);
		unit.setComment(CommentType.PRE, before == null || before.isEmpty() ? text : before + "\n" + text);
		return null;
	}

	/** Undoes these changes, and what the automatic analysis of Ghidra did because of them. false: something else came after. */
	static boolean undo(Program program, String title) throws IOException {
		if (!program.canUndo()) {
			return false;
		}
		List<String> names = new ArrayList<>(program.getAllUndoNames());
		if (!names.get(0).equals(program.getUndoName())) {
			Collections.reverse(names);
		}
		int n = names.indexOf(title);
		if (n < 0 || !names.subList(0, n).stream().allMatch("Auto Analysis"::equals)) {
			return false;
		}
		for (int i = 0; i <= n; i++) {
			program.undo();
		}
		return true;
	}

	/** This binary, as the analysis project of the app writes it. null when Ghidra does not know its hash. */
	static JsonObject fileInfo(Program program) {
		String sha256 = program.getExecutableSHA256();
		if (sha256 == null || !sha256.matches("[0-9a-fA-F]{64}")) {
			return null;
		}
		String format = String.valueOf(program.getExecutableFormat());
		Language language = program.getLanguage();
		int bits = language.getLanguageDescription().getSize();
		String processor = language.getProcessor().toString().toLowerCase(Locale.ROOT);
		String path = String.valueOf(program.getExecutablePath());
		if (path.matches("/[A-Za-z]:/.*")) {
			path = path.substring(1); // Ghidra writes C:\ as /C:/
		}
		JsonObject info = new JsonObject();
		info.addProperty("sha256", sha256.toLowerCase(Locale.ROOT));
		info.addProperty("md5", program.getExecutableMD5() == null ? "" : program.getExecutableMD5().toLowerCase(Locale.ROOT));
		info.addProperty("name", new File(path).getName());
		info.addProperty("path", path);
		info.addProperty("size", new File(path).length());
		info.addProperty("kind", format.contains("(PE)") ? "pe" : format.contains("(ELF)") ? "elf" : format.contains("Mach-O") ? "macho" : "raw");
		info.addProperty("arch", processor.equals("x86") ? bits == 64 ? "x64" : "x86" : processor.equals("aarch64") ? "arm64" : processor);
		info.addProperty("imageBase", "0x" + Long.toHexString(program.getImageBase().getOffset()));
		return info;
	}
}

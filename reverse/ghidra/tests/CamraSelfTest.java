// A script is in a class loader of its own: the test is in a jar next to the plugin, to reach its classes. See run.sh.
import ghidra.app.script.GhidraScript;
import ghidra.program.model.listing.Program;

public class CamraSelfTest extends GhidraScript {
	@Override
	public void run() throws Exception {
		Class.forName("camra.SelfTest", true, GhidraScript.class.getClassLoader())
			.getMethod("run", GhidraScript.class, Program.class, String[].class)
			.invoke(null, this, currentProgram, getScriptArgs());
	}
}

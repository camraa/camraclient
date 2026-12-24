package camra;

import docking.action.builder.ActionBuilder;
import ghidra.app.CorePluginPackage;
import ghidra.app.context.ProgramLocationActionContext;
import ghidra.app.plugin.PluginCategoryNames;
import ghidra.app.plugin.ProgramPlugin;
import ghidra.framework.plugintool.PluginInfo;
import ghidra.framework.plugintool.PluginTool;
import ghidra.framework.plugintool.util.PluginStatus;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.Program;

//@formatter:off
@PluginInfo(
	status = PluginStatus.RELEASED,
	packageName = CorePluginPackage.NAME,
	category = PluginCategoryNames.ANALYSIS,
	shortDescription = "CAMRA: explain, rename and comment a function",
	description = "Right-click in a function, Analyse with CAMRA: explanation, and names and comments to check before they are applied. Needs a camra.fr account."
)
//@formatter:on
public class CamraPlugin extends ProgramPlugin {
	private final CamraProvider provider;

	public CamraPlugin(PluginTool tool) {
		super(tool);
		provider = new CamraProvider(tool, getName());
	}

	@Override
	protected void init() {
		super.init();
		new ActionBuilder("Analyse with CAMRA", getName()).withContext(ProgramLocationActionContext.class)
			.popupMenuPath(provider.texts.get("menu"))
			.popupMenuGroup("Camra")
			.keyBinding("ctrl alt shift C")
			.enabledWhen(context -> function(context) != null)
			.onAction(context -> provider.show(function(context)))
			.buildAndInstall(tool);
	}

	private static Function function(ProgramLocationActionContext context) {
		Program program = context.getProgram();
		return program == null || context.getAddress() == null ? null : program.getFunctionManager().getFunctionContaining(context.getAddress());
	}

	@Override
	protected void programClosed(Program program) {
		provider.forget(program);
	}

	@Override
	protected void dispose() {
		provider.dispose();
		super.dispose();
	}
}

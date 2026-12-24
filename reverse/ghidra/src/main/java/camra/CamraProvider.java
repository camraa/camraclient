package camra;

import java.awt.*;
import java.io.IOException;
import java.net.InetAddress;
import java.net.URI;
import java.util.*;
import java.util.List;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.BooleanSupplier;

import javax.swing.*;
import javax.swing.Timer;
import javax.swing.table.*;

import com.google.gson.JsonObject;

import docking.ActionContext;
import ghidra.framework.plugintool.ComponentProviderAdapter;
import ghidra.framework.plugintool.PluginTool;
import ghidra.program.model.address.Address;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.Program;
import ghidra.util.BrowserLoader;
import ghidra.util.task.TaskLauncher;
import ghidra.util.task.TaskMonitor;

/** The CAMRA window of Ghidra: what is sent, the explanation, the proposals to check, apply and undo. */
class CamraProvider extends ComponentProviderAdapter {
	private static final int CHECK = 0, KIND = 1, OLD = 2, NEW = 3, WHY = 4;

	final Core.Store store = new Core.Store();
	final Core.Texts texts = new Core.Texts(store.get("language", ""));
	private final Core.Api api = new Core.Api(store);

	/** An analysis already paid, kept until the program is closed. */
	private static final class Result {
		Core.Code code;
		Core.Answer answer;
		long cost;
		int applied = -1; // -1: not applied
		String title;
		JsonObject info, before;
		long rva;
	}

	private record Key(Program program, Address entry) {
	}

	private final Map<Key, Result> results = new HashMap<>();
	private Function function;
	private AtomicBoolean job; // set to true to stop the work in progress
	private boolean analysing;
	private long since;

	private final JPanel panel = new JPanel(new BorderLayout(6, 6));
	private final JTextArea title = text(true), note = text(false), status = text(false), explanation = text(false);
	private final JComboBox<String> model = new JComboBox<>(Core.MODELS.toArray(String[]::new));
	private final JTextField question = new JTextField();
	private final JButton go = new JButton(), signOut = new JButton(), applyButton = new JButton(), undoButton = new JButton();
	private final JTextArea balance = text(false);
	private final Model rows = new Model();
	private final JTable table = new JTable(rows);
	private final Timer clock = new Timer(1000, e -> tick());

	CamraProvider(PluginTool tool, String owner) {
		super(tool, "CAMRA", owner);
		build();
		setDefaultWindowPosition(docking.WindowPosition.RIGHT);
		setTitle("CAMRA");
		addToTool();
		buttons();
	}

	/** Names and strings of the binary are shown in the window: a JTextArea never reads them as HTML, a JLabel would. */
	private static JTextArea text(boolean bold) {
		JTextArea area = new JTextArea();
		area.setFocusable(false);
		area.setEditable(false);
		area.setLineWrap(true);
		area.setWrapStyleWord(true);
		area.setOpaque(false);
		Font font = UIManager.getFont("Label.font");
		if (font != null) {
			area.setFont(bold ? font.deriveFont(Font.BOLD) : font);
		}
		return area;
	}

	private void build() {
		signOut.setText(texts.get("signout"));
		applyButton.setText(texts.get("apply"));
		undoButton.setText(texts.get("undo"));
		model.setSelectedItem(store.get("model", Core.MODELS.get(0)));
		model.getAccessibleContext().setAccessibleName(texts.get("model"));
		model.setToolTipText(texts.get("model"));
		note.setText(texts.get("note") + " " + texts.get("legal"));

		JPanel head = new JPanel(new BorderLayout(6, 6));
		head.add(title, BorderLayout.CENTER);
		head.add(model, BorderLayout.EAST);
		JLabel label = new JLabel(texts.get("question"));
		label.setLabelFor(question);
		JPanel ask = new JPanel(new BorderLayout(6, 2));
		ask.add(label, BorderLayout.NORTH);
		ask.add(question, BorderLayout.CENTER);
		JPanel row = new JPanel(new BorderLayout(6, 6));
		row.add(go, BorderLayout.WEST);
		row.add(signOut, BorderLayout.EAST);
		JPanel top = new JPanel();
		top.setLayout(new BoxLayout(top, BoxLayout.Y_AXIS));
		for (JComponent c : new JComponent[] { head, ask, row, balance, note, status }) {
			c.setAlignmentX(Component.LEFT_ALIGNMENT);
			top.add(c);
			top.add(Box.createVerticalStrut(6));
		}

		table.setRowHeight(table.getRowHeight() + 6);
		DefaultTableCellRenderer plain = new DefaultTableCellRenderer() {
			@Override
			public Component getTableCellRendererComponent(JTable t, Object value, boolean selected, boolean focus, int r, int c) {
				super.getTableCellRendererComponent(t, value, selected, focus, r, c);
				setToolTipText(value == null || value.toString().isEmpty() ? null : " " + value); // the space: a tooltip that starts with <html> is read as HTML
				return this;
			}
		};
		plain.putClientProperty("html.disable", Boolean.TRUE);
		table.setDefaultRenderer(String.class, plain);
		int[] widths = { 28, 170, 110, 260, 140 };
		for (int i = 0; i < widths.length; i++) {
			table.getColumnModel().getColumn(i).setPreferredWidth(widths[i]);
		}
		table.getColumnModel().getColumn(CHECK).setMaxWidth(32);
		table.putClientProperty("terminateEditOnFocusLost", Boolean.TRUE);
		rows.addTableModelListener(e -> buttons());

		explanation.setMargin(new Insets(6, 6, 6, 6));
		explanation.setFocusable(true); // can be copied
		JScrollPane above = new JScrollPane(explanation), below = new JScrollPane(table);
		above.setPreferredSize(new Dimension(400, 220));
		below.setPreferredSize(new Dimension(400, 260));
		JSplitPane split = new JSplitPane(JSplitPane.VERTICAL_SPLIT, above, below);
		split.setResizeWeight(0.45);
		JPanel foot = new JPanel(new GridLayout(0, 1, 6, 6));
		foot.add(applyButton);
		foot.add(undoButton);
		panel.setBorder(BorderFactory.createEmptyBorder(8, 8, 8, 8));
		panel.setPreferredSize(new Dimension(620, 720));
		panel.add(top, BorderLayout.NORTH);
		panel.add(split, BorderLayout.CENTER);
		panel.add(foot, BorderLayout.SOUTH);

		go.addActionListener(e -> mainButton());
		signOut.addActionListener(e -> leave());
		applyButton.addActionListener(e -> applyChanges());
		undoButton.addActionListener(e -> undo());
	}

	@Override
	public JComponent getComponent() {
		return panel;
	}

	@Override
	public void componentShown() {
		if (!api.key().isEmpty()) {
			readBalance();
		}
	}

	@Override
	public ActionContext getActionContext(java.awt.event.MouseEvent event) {
		return null;
	}

	void show(Function f) {
		tool.showComponentProvider(this, true);
		if (job != null) { // one analysis at a time: the window comes to the front, nothing else
			return;
		}
		function = f;
		display();
	}

	void forget(Program program) {
		results.keySet().removeIf(k -> k.program() == program);
		if (function != null && function.getProgram() == program) {
			stop();
			function = null;
			title.setText("");
			explanation.setText("");
			rows.set(null);
			status.setText("");
			buttons();
		}
	}

	void dispose() {
		stop();
		clock.stop();
		removeFromTool();
	}

	// ---------------------------------------------------------------- display

	private Result found() {
		return function == null ? null : results.get(new Key(function.getProgram(), function.getEntryPoint()));
	}

	private void display() {
		title.setText(function.getName() + "  " + function.getEntryPoint());
		Result r = found();
		explanation.setText(r == null ? "" : r.answer.explanation());
		explanation.setCaretPosition(0);
		rows.set(r);
		List<String> messages = new ArrayList<>();
		if (r != null) {
			if (!r.answer.readable()) {
				messages.add(texts.get("unreadable"));
			}
			else if (r.answer.changes().isEmpty()) {
				messages.add(texts.get("none"));
			}
			if (r.cost > 0) {
				messages.add(texts.get("cost", "n", texts.number(r.cost)));
			}
			if (r.applied >= 0) {
				messages.add(texts.get("applied", "n", r.applied));
				List<String> failed = r.answer.changes().stream().filter(c -> c.checked && c.failure != null)
					.map(c -> c.proposed.substring(0, Math.min(40, c.proposed.length())) + " (" + texts.get(c.failure) + ")").toList();
				if (!failed.isEmpty()) {
					messages.add(texts.get("failed", "list", String.join(", ", failed)));
				}
			}
			if (!r.code.decompiled) {
				messages.add(texts.get("asm"));
			}
			if (r.code.sent() < r.code.lines.size()) {
				messages.add(texts.get("truncated", "n", r.code.sent()));
			}
		}
		say(String.join("\n", messages));
		buttons();
	}

	private void say(String text) {
		status.setText(text);
		status.setVisible(!text.isEmpty());
		panel.revalidate();
	}

	private void buttons() {
		boolean busy = job != null, key = !api.key().isEmpty();
		Result r = found();
		go.setText(texts.get(busy ? "cancel" : !key ? "signin" : r != null ? "again" : "analyze"));
		go.setEnabled(busy || !key || function != null);
		signOut.setVisible(key && !busy);
		balance.setVisible(key && !balance.getText().isEmpty());
		model.setEnabled(!busy);
		question.setEnabled(!busy);
		applyButton.setEnabled(!busy && r != null && r.applied < 0 && r.answer.changes().stream().anyMatch(c -> c.checked));
		undoButton.setEnabled(!busy && r != null && r.applied > 0);
	}

	private final class Model extends AbstractTableModel {
		private final String[] titles = { "", texts.get("col.kind"), texts.get("col.old"), texts.get("col.new"), texts.get("col.why") };
		private Result result;

		void set(Result r) {
			if (table.isEditing()) {
				table.getCellEditor().cancelCellEditing();
			}
			result = r;
			fireTableDataChanged();
		}

		@Override
		public int getRowCount() {
			return result == null ? 0 : result.answer.changes().size();
		}

		@Override
		public int getColumnCount() {
			return titles.length;
		}

		@Override
		public String getColumnName(int c) {
			return titles[c];
		}

		@Override
		public Class<?> getColumnClass(int c) {
			return c == CHECK ? Boolean.class : String.class;
		}

		@Override
		public boolean isCellEditable(int r, int c) { // a proposal can be corrected before it is applied
			return (c == CHECK || c == NEW) && result.applied < 0 && job == null;
		}

		@Override
		public Object getValueAt(int r, int c) {
			Core.Change change = result.answer.changes().get(r);
			return switch (c) {
				case CHECK -> change.checked && change.failure == null;
				case KIND -> texts.get("kind." + change.kind) + (change.line > 0 ? ", " + texts.get("line", "n", change.line) : "");
				case OLD -> change.old;
				case NEW -> change.proposed;
				default -> change.why;
			};
		}

		@Override
		public void setValueAt(Object value, int r, int c) {
			Core.Change change = result.answer.changes().get(r);
			if (c == CHECK) {
				change.checked = (Boolean) value;
			}
			else {
				change.proposed = value.toString().strip();
			}
			fireTableRowsUpdated(r, r);
		}
	}

	// ---------------------------------------------------------------- work outside the Swing thread

	private interface Work<T> {
		T run(BooleanSupplier stopped) throws Exception;
	}

	private interface Done<T> {
		void run(T result, Exception error);
	}

	private <T> void start(Work<T> work, Done<T> done) {
		AtomicBoolean stop = job = new AtomicBoolean();
		since = System.nanoTime();
		Thread thread = new Thread(() -> {
			T result = null;
			Exception error = null;
			try {
				result = work.run(stop::get);
			}
			catch (Core.Stopped e) {
				return;
			}
			catch (Exception e) { // shown to the user: a thread that dies in silence would leave the window waiting
				error = e;
			}
			T r = result;
			Exception x = error;
			SwingUtilities.invokeLater(() -> {
				if (job == stop) {
					ended();
					done.run(r, x);
					buttons();
				}
			});
		}, "CAMRA");
		thread.setDaemon(true);
		thread.start();
		buttons();
	}

	private void ended() {
		job = null;
		analysing = false;
		clock.stop();
	}

	private void stop() {
		if (job != null) {
			job.set(true);
			ended();
			buttons();
		}
	}

	private void tick() {
		say(texts.get("waiting", "s", (System.nanoTime() - since) / 1_000_000_000L));
	}

	private String explain(Exception e) {
		if (e instanceof Core.ApiException a) {
			return a.status == 401 ? texts.get("err.key") : a.getMessage();
		}
		return e instanceof IOException ? texts.get("err.network", "error", e.getMessage()) : e.toString();
	}

	// ---------------------------------------------------------------- buttons

	private void mainButton() {
		if (job != null) {
			boolean paid = analysing;
			stop();
			say(paid ? texts.get("stopped") : "");
		}
		else if (api.key().isEmpty()) {
			signIn();
		}
		else {
			analyze();
		}
	}

	private void signIn() {
		start(stopped -> {
			String host;
			try {
				host = InetAddress.getLocalHost().getHostName();
			}
			catch (IOException e) {
				host = "";
			}
			return api.signIn("Ghidra, " + host, (code, url) -> SwingUtilities.invokeLater(() -> {
				if (job != null) {
					say(texts.get("signin.wait", "code", code));
					openBrowser(url);
				}
			}), stopped);
		}, (result, error) -> {
			if (error != null) {
				say(explain(error));
			}
			else if (!"approved".equals(result)) {
				say(texts.get("denied".equals(result) ? "signin.denied" : "signin.expired"));
			}
			else {
				say("");
				readBalance();
			}
		});
	}

	private void openBrowser(String url) {
		try {
			if (url.startsWith("https://")) {
				BrowserLoader.display(URI.create(url).toURL(), null, tool);
			}
		}
		catch (IOException | IllegalArgumentException e) {
			say(status.getText() + "\n" + url);
		}
	}

	private void leave() {
		try {
			store.set("key", "");
		}
		catch (IOException e) {
			say(e.toString());
		}
		balance.setText("");
		buttons();
	}

	private void setBalance(Long n) {
		balance.setText(n == null ? "" : texts.get("balance", "n", texts.number(n)));
		buttons();
	}

	private void readBalance() {
		Thread thread = new Thread(() -> {
			Long n = api.balance();
			SwingUtilities.invokeLater(() -> setBalance(n));
		}, "CAMRA balance");
		thread.setDaemon(true);
		thread.start();
	}

	private void analyze() {
		Function f = function;
		if (f.isDeleted()) {
			say(texts.get("nofunc"));
			return;
		}
		String chosen = (String) model.getSelectedItem(), asked = question.getText();
		say(texts.get("reading"));
		start(stopped -> {
			store.set("model", chosen);
			Core.Code code = Programs.read(tool, f, TaskMonitor.DUMMY);
			if (stopped.getAsBoolean()) {
				throw new Core.Stopped();
			}
			SwingUtilities.invokeLater(() -> {
				if (job != null) {
					analysing = true;
					clock.start();
					tick();
				}
			});
			Long before = api.balance();
			String answer = api.chat(chosen, Core.messages(code, asked, texts.language), stopped);
			Long after = api.balance();
			Result r = new Result();
			r.code = code;
			r.answer = Core.readAnswer(answer, code);
			r.cost = before != null && after != null ? Math.max(0, before - after) : 0;
			SwingUtilities.invokeLater(() -> setBalance(after));
			return r;
		}, (r, error) -> {
			if (error != null) {
				say(explain(error));
				if (error instanceof Core.ApiException a && a.status == 401) {
					leave();
				}
				return;
			}
			results.put(new Key(f.getProgram(), f.getEntryPoint()), r);
			display();
		});
	}

	private void applyChanges() {
		if (table.isEditing()) {
			table.getCellEditor().stopCellEditing();
		}
		Result r = found();
		List<Core.Change> changes = r.answer.changes().stream().filter(c -> c.checked).toList();
		if (changes.isEmpty() || function.isDeleted()) {
			return;
		}
		r.title = "CAMRA " + function.getEntryPoint();
		int[] done = new int[1];
		TaskLauncher.launchModal("CAMRA", monitor -> done[0] = Programs.apply(tool, function, r.code, changes, r.title, monitor));
		r.applied = done[0];
		display();
		if (r.applied > 0) {
			saveProject(r);
		}
	}

	/** The names also go to the analysis project of the CAMRA app. */
	private void saveProject(Result r) {
		try {
			JsonObject info = Programs.fileInfo(function.getProgram());
			Address base = function.getProgram().getImageBase();
			if (info == null || !base.hasSameAddressSpace(function.getEntryPoint())) {
				return;
			}
			long rva = function.getEntryPoint().subtract(base);
			String summary = r.answer.changes().stream().filter(c -> c.kind.equals("summary") && c.checked && c.failure == null).map(c -> c.proposed).findFirst().orElse("");
			r.before = Core.saveFunction(info, rva, function.getName(), r.code.name, function.getPrototypeString(true, false), summary);
			r.info = info;
			r.rva = rva;
		}
		catch (IOException | RuntimeException e) {
			say(status.getText() + "\n" + texts.get("err.project", "error", e.getMessage()));
		}
	}

	private void undo() {
		Result r = found();
		Program program = function.getProgram();
		try {
			if (!Programs.undo(program, r.title)) {
				say(texts.get("undo.other"));
				return;
			}
		}
		catch (IOException e) {
			say(e.toString());
			return;
		}
		int n = r.applied;
		r.applied = -1;
		r.answer.changes().forEach(c -> c.failure = null);
		display();
		say(texts.get("undone", "n", n));
		if (r.info != null) {
			try {
				Core.restoreFunction(r.info, r.rva, r.before);
			}
			catch (IOException | RuntimeException e) {
				say(status.getText() + "\n" + texts.get("err.project", "error", e.getMessage()));
			}
			r.info = null;
		}
	}
}

package dev.woody.efinspector.ui.plan

import com.intellij.openapi.Disposable
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.ui.components.JBLabel
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import dev.woody.efinspector.protocol.PlanEntry
import dev.woody.efinspector.protocol.PlanLabel
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.DetailTab
import dev.woody.efinspector.ui.Format
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.StatePanel
import java.awt.BorderLayout
import java.awt.FlowLayout
import javax.swing.BoxLayout
import javax.swing.JButton
import javax.swing.JPanel

/** The plan from the background snapshot, drawn graphically, with its label. */
class PlanTab(private val project: Project, private val service: InspectorService, parent: Disposable) : DetailTab {
    override val title = "Plan"

    private val view = PlanView(parent)
    private val plans = ComboBox<PlanItem>()
    private val refresh = JButton("Refresh")
    private val openXml = JButton("Open XML")
    private val save = JButton("Save .sqlplan")
    private val replay = JButton("Replay for actual plan")
    private val label = JBLabel().apply { setCopyable(true) }
    private val notes = JBLabel().apply { foreground = UIUtil.getContextHelpForeground() }
    private val content = JPanel(BorderLayout())
    private val state = StatePanel(content, parent)
    private var selection: Selection? = null
    private var shownXml: String? = null
    private var updating = false

    override val component = state

    private data class PlanItem(val entry: PlanEntry, val text: String) {
        override fun toString() = text
    }

    init {
        val buttons = JPanel(FlowLayout(FlowLayout.LEFT, 4, 0)).apply {
            add(plans)
            add(refresh)
            add(openXml)
            add(save)
            add(replay)
        }
        val header = JPanel().apply {
            layout = BoxLayout(this, BoxLayout.Y_AXIS)
            border = JBUI.Borders.empty(4)
            add(buttons)
            add(label)
            add(notes)
        }
        content.add(header, BorderLayout.NORTH)
        content.add(view, BorderLayout.CENTER)

        plans.addActionListener { if (!updating) showSelectedPlan() }
        refresh.addActionListener {
            val s = selection ?: return@addActionListener
            service.request(s.run.id, RequestKind.SNAPSHOT, s.group.sqlHash)
        }
        openXml.addActionListener { current()?.let { PlanActions.openXml(project, it) } }
        save.addActionListener { current()?.let { PlanActions.save(project, it) } }
        replay.addActionListener { confirmReplay() }
    }

    private fun current(): PlanEntry? = (plans.selectedItem as? PlanItem)?.entry

    override fun show(selection: Selection?) {
        this.selection = selection
        if (selection == null) {
            state.showEmpty("Select a statement.")
            return
        }
        val planState = PlanStates.stateOf(selection)
        val connected = selection.run.connected
        val result = planState?.snapshot
        if (!PlanStates.apply(state, result, planState?.pending?.contains(RequestKind.SNAPSHOT) == true, connected,
                "Reading the plan from SQL Server...")) return
        result!!

        val refreshing = planState.pending.contains(RequestKind.SNAPSHOT)
        refresh.isEnabled = connected && !refreshing
        refresh.text = if (refreshing) "Refreshing..." else "Refresh"
        refresh.toolTipText = if (connected) "Read the plan again from SQL Server." else "The app has exited; plans can only be read while it runs."

        val replayResult = planState.responses[RequestKind.REPLAY]
        val replaying = planState.pending.contains(RequestKind.REPLAY)
        val linq = selection.group.latest?.command?.source == "LinqQuery"
        replay.isEnabled = connected && linq && !replaying
        replay.text = if (replaying) "Replaying..." else "Replay for actual plan"
        replay.toolTipText = when {
            !connected -> "The app has exited."
            !linq -> "Only LINQ queries can be replayed; this command came from ${selection.group.latest?.command?.source}."
            else -> "Runs the query again with the latest values under SET STATISTICS XML ON for an actual plan. Read-only queries only."
        }

        val all = result.plans + replayResult?.plans.orEmpty()
        val items = all.withIndex().map { (i, p) -> PlanItem(p, describe(p, i, all)) }
        val previous = current()
        updating = true
        plans.removeAllItems()
        items.forEach(plans::addItem)
        plans.selectedItem = items.firstOrNull { it.entry == previous } ?: items.firstOrNull()
        updating = false

        val replayNotes = replayResult?.let { r ->
            if (r.status == dev.woody.efinspector.protocol.PlanStatus.OK) r.notes else listOfNotNull("Replay: " + (r.message ?: r.status))
        }.orEmpty()
        val allNotes = result.notes + replayNotes
        notes.text = if (allNotes.isEmpty()) "" else "<html>" + PlanStates.html(allNotes.joinToString("\n")) + "</html>"
        if (items.isEmpty()) {
            state.showEmpty("SQL Server returned no plan.")
            return
        }
        showSelectedPlan()
        state.showContent()
    }

    private fun confirmReplay() {
        val s = selection ?: return
        val answer = com.intellij.openapi.ui.Messages.showOkCancelDialog(
            project,
            "Replay runs this query again against ${s.group.latest?.command?.database ?: "the database"} with the latest captured values, " +
                "under SET STATISTICS XML ON, to get an actual plan with real row counts.\n\n" +
                "Only a single read-only SELECT from a LINQ query is replayed; the agent refuses anything else. " +
                "The query's results are discarded, but it does run, with its normal cost.",
            "Replay for Actual Plan",
            "Replay",
            com.intellij.openapi.ui.Messages.getCancelButton(),
            com.intellij.openapi.ui.Messages.getQuestionIcon(),
        )
        if (answer == com.intellij.openapi.ui.Messages.OK) service.request(s.run.id, RequestKind.REPLAY, s.group.sqlHash)
    }

    private fun describe(plan: PlanEntry, index: Int, all: List<PlanEntry>): String {
        val sameLabel = all.filter { it.label == plan.label }
        val position = if (sameLabel.size > 1) " ${sameLabel.indexOf(plan) + 1} of ${sameLabel.size}" else ""
        val statement = plan.statementText?.let { "  " + Format.oneLine(it, 60) } ?: ""
        return "${plan.label}$position$statement"
    }

    private fun showSelectedPlan() {
        val plan = current() ?: return
        label.text = "<html><b>${plan.label}</b>: " + PlanStates.html(PlanLabel.describe(plan.label).substringAfter(": ")) +
            (plan.queryHash?.let { "<br>QueryHash $it" } ?: "") + "</html>"
        if (plan.xml != shownXml) {
            shownXml = plan.xml
            view.show(plan.xml)
        }
    }
}

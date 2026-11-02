package dev.woody.efinspector.ui.plan

import com.intellij.openapi.Disposable
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.openapi.ui.Messages
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.table.JBTable
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import dev.woody.efinspector.protocol.PlanEntry
import dev.woody.efinspector.protocol.PlanLabel
import dev.woody.efinspector.protocol.Permissions
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.protocol.SetOptions
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.DetailTab
import dev.woody.efinspector.ui.Format
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.StatePanel
import java.awt.BorderLayout
import java.awt.FlowLayout
import java.util.Locale
import javax.swing.BoxLayout
import javax.swing.JButton
import javax.swing.JPanel
import javax.swing.table.DefaultTableModel

/** Execution stats from sys.dm_exec_query_stats and set options from sys.dm_exec_plan_attributes. */
class StatsTab(private val project: Project, private val service: InspectorService, parent: Disposable) : DetailTab {
    override val title = "Stats"

    private val rows = ComboBox<RowItem>()
    private val model = object : DefaultTableModel(arrayOf("Measure", "Value"), 0) {
        override fun isCellEditable(row: Int, column: Int) = false
    }
    private val note = JBLabel().apply { foreground = UIUtil.getContextHelpForeground() }
    private val permissions = JBLabel()
    private val enablePlanStats = JButton("Turn on LAST_QUERY_PLAN_STATS")
    private val content = JPanel(BorderLayout())
    private val state = StatePanel(content, parent)
    private var selection: Selection? = null
    private var currentPermissions: Permissions? = null
    private var updating = false

    override val component = state

    private data class RowItem(val entry: PlanEntry, val text: String) {
        override fun toString() = text
    }

    init {
        val top = JPanel().apply {
            layout = BoxLayout(this, BoxLayout.Y_AXIS)
            border = JBUI.Borders.empty(4)
            add(JPanel(FlowLayout(FlowLayout.LEFT, 4, 0)).apply { add(JBLabel("Plan cache row:")); add(rows) })
            add(note)
        }
        val bottom = JPanel().apply {
            layout = BoxLayout(this, BoxLayout.Y_AXIS)
            border = JBUI.Borders.empty(4)
            add(permissions)
            add(JPanel(FlowLayout(FlowLayout.LEFT, 0, 4)).apply { add(enablePlanStats) })
        }
        content.add(top, BorderLayout.NORTH)
        content.add(JBScrollPane(JBTable(model)), BorderLayout.CENTER)
        content.add(bottom, BorderLayout.SOUTH)
        rows.addActionListener { if (!updating) showRow() }
        enablePlanStats.addActionListener { confirmEnablePlanStats() }
    }

    override fun show(selection: Selection?) {
        this.selection = selection
        if (selection == null) {
            state.showEmpty("Select a statement.")
            return
        }
        val planState = PlanStates.stateOf(selection)
        val result = planState?.snapshot
        if (!PlanStates.apply(state, result, planState?.pending?.contains(RequestKind.SNAPSHOT) == true,
                selection.run.connected, "Reading stats from SQL Server...")) return
        result!!
        currentPermissions = result.permissions
        updatePermissions(result.permissions, selection.run.connected, planState.pending.contains(RequestKind.ENABLE_PLAN_STATS))

        val withStats = result.plans.filter { it.stats != null || it.queryStore != null }
        if (withStats.isEmpty()) {
            val why = result.notes.firstOrNull { it.contains("RECOMPILE") || it.contains("no entry") || it.contains("can't read") }
            model.rowCount = 0
            note.text = "<html>" + PlanStates.html(why ?: "SQL Server has no stats for this statement.") + "</html>"
            rows.isVisible = false
            state.showContent()
            return
        }
        rows.isVisible = true
        val previous = rows.selectedItem as? RowItem
        updating = true
        rows.removeAllItems()
        withStats.withIndex().forEach { (i, p) ->
            rows.addItem(RowItem(p, "${i + 1}. ${p.label}" + (p.statementText?.let { "  " + Format.oneLine(it, 60) } ?: "")))
        }
        rows.selectedIndex = (0 until rows.itemCount).firstOrNull { rows.getItemAt(it).entry == previous?.entry } ?: 0
        updating = false
        showRow()
        state.showContent()
    }

    private fun showRow() {
        val entry = (rows.selectedItem as? RowItem)?.entry ?: return
        model.rowCount = 0
        entry.stats?.let { s ->
            note.text = "<html>Plan cache stats since the plan was compiled. Times in milliseconds.</html>"
            fun add(name: String, value: Any) = model.addRow(arrayOf(name, value.toString()))
            add("Executions", s.executionCount)
            add("Total elapsed", ms(s.totalElapsedTimeUs))
            add("Average elapsed", ms(if (s.executionCount > 0) s.totalElapsedTimeUs / s.executionCount else 0))
            add("Min / max elapsed", "${ms(s.minElapsedTimeUs)} / ${ms(s.maxElapsedTimeUs)}")
            add("Last elapsed", ms(s.lastElapsedTimeUs))
            add("Total CPU", ms(s.totalWorkerTimeUs))
            add("Last CPU", ms(s.lastWorkerTimeUs))
            add("Total logical reads", s.totalLogicalReads)
            add("Last logical reads", s.lastLogicalReads)
            add("Total physical reads", s.totalPhysicalReads)
            add("Total logical writes", s.totalLogicalWrites)
            add("Total rows", s.totalRows)
            add("Last rows", s.lastRows)
            add("Compiled at", s.creationTime)
            add("Last execution", s.lastExecutionTime)
            add("Plan generation", s.planGeneration)
            add("Set options", s.setOptions?.let { "$it: " + SetOptions.names(it).joinToString(", ") } ?: "unknown")
        }
        entry.queryStore?.let { q ->
            note.text = "<html>${PlanStates.html(PlanLabel.describe(entry.label))} Averages over all Query Store intervals.</html>"
            fun add(name: String, value: Any?) = model.addRow(arrayOf(name, value?.toString() ?: "n/a"))
            add("Executions", q.countExecutions)
            add("Average duration", q.avgDurationUs?.let { ms(it.toLong()) })
            add("Average CPU", q.avgCpuUs?.let { ms(it.toLong()) })
            add("Average logical reads", q.avgLogicalReads?.let { String.format(Locale.ROOT, "%.1f", it) })
            add("Average rows", q.avgRows?.let { String.format(Locale.ROOT, "%.1f", it) })
            add("Compiles", q.countCompiles)
            add("Forced plan", if (q.isForced) "yes" else "no")
            add("Query id / plan id", "${q.queryId} / ${q.planId}")
        }
    }

    private fun ms(us: Long) = String.format(Locale.ROOT, "%.3f", us / 1000.0)

    private fun updatePermissions(p: Permissions?, connected: Boolean, enabling: Boolean) {
        if (p == null) {
            permissions.text = ""
            enablePlanStats.isVisible = false
            return
        }
        fun yes(b: Boolean) = if (b) "yes" else "no"
        permissions.text = "<html>SQL Server ${PlanStates.html(p.productVersion)}, database ${PlanStates.html(p.database)}. " +
            "Read plan cache: ${yes(p.canReadPlanCache)}. SHOWPLAN: ${yes(p.showplan)}. VIEW DATABASE STATE: ${yes(p.viewDatabaseState)}. " +
            "LAST_QUERY_PLAN_STATS: ${if (p.lastQueryPlanStats) "on" else "off"}.</html>"
        enablePlanStats.isVisible = !p.lastQueryPlanStats
        enablePlanStats.isEnabled = connected && p.alterScopedConfiguration && !enabling
        enablePlanStats.text = if (enabling) "Turning on..." else "Turn on LAST_QUERY_PLAN_STATS"
        enablePlanStats.toolTipText = when {
            !connected -> "The app has exited."
            !p.alterScopedConfiguration -> "This login lacks ALTER ANY DATABASE SCOPED CONFIGURATION."
            else -> "Keeps the last actual plan for each cached plan in this database."
        }
    }

    private fun confirmEnablePlanStats() {
        val s = selection ?: return
        val database = currentPermissions?.database ?: "this database"
        val answer = Messages.showOkCancelDialog(
            project,
            "This runs ALTER DATABASE SCOPED CONFIGURATION SET LAST_QUERY_PLAN_STATS = ON in $database.\n\n" +
                "SQL Server then keeps the last actual plan, with actual row counts, for every cached plan in that database. " +
                "It adds a small cost to every query and stays on until someone turns it off. " +
                "It needs ALTER ANY DATABASE SCOPED CONFIGURATION.",
            "Turn On LAST_QUERY_PLAN_STATS",
            "Turn On",
            Messages.getCancelButton(),
            Messages.getQuestionIcon(),
        )
        if (answer == Messages.OK) service.request(s.run.id, RequestKind.ENABLE_PLAN_STATS, s.group.sqlHash)
    }
}

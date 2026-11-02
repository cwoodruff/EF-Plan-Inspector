package dev.woody.efinspector.ui.plan

import com.intellij.openapi.Disposable
import com.intellij.ui.JBSplitter
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.table.JBTable
import com.intellij.util.ui.FormBuilder
import com.intellij.util.ui.JBUI
import dev.woody.efinspector.model.PlanState
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.ToolbarTab
import java.awt.BorderLayout
import java.util.Locale
import javax.swing.JButton
import javax.swing.table.DefaultTableModel

/** Query Store history by query hash: plans over time, forced plans, hints and variants. */
class HistoryTab(service: InspectorService, parent: Disposable) : ToolbarTab(service, parent, RequestKind.HISTORY, autoRequest = true) {
    override val title = "History"

    private val refresh = JButton("Refresh")
    private val summary = JBLabel()
    private val plans = table("Plan", "Query", "Forced", "Variant", "Executions", "Avg duration ms", "Avg reads", "Avg rows", "First compile", "Last execution", "Force failures")
    private val intervals = table("Plan", "Interval start", "Interval end", "Executions", "Avg duration ms", "Avg reads")
    private val extras = JBLabel()

    init {
        toolbar.add(refresh)
        refresh.addActionListener { request() }
        val lower = FormBuilder.createFormBuilder()
            .addLabeledComponentFillVertically("Runtime stats by interval", JBScrollPane(JBTable(intervals)))
            .addComponent(extras)
            .panel
        content.add(summary.apply { border = JBUI.Borders.empty(4) }, BorderLayout.NORTH)
        content.add(JBSplitter(true, 0.5f).apply {
            firstComponent = JBScrollPane(JBTable(plans))
            secondComponent = lower
        }, BorderLayout.CENTER)
    }

    private fun table(vararg columns: String) = object : DefaultTableModel(columns, 0) {
        override fun isCellEditable(row: Int, column: Int) = false
    }

    override fun updateToolbar(selection: Selection?) {
        val connected = selection?.run?.connected == true
        val pending = selection?.let { pending(it.run.plans[it.group.sqlHash]) } == true
        refresh.isEnabled = connected && !pending
        refresh.toolTipText = if (connected) "Read Query Store again." else "The app has exited; Query Store is read through it."
    }

    override fun render(selection: Selection, planState: PlanState?) {
        val result = planState?.responses?.get(RequestKind.HISTORY)
        if (result == null) {
            when {
                pending(planState) -> state.showLoading("Reading Query Store...")
                else -> state.showEmpty("Query Store history is read while the app runs. Run the app again to see it.")
            }
            return
        }
        if (!PlanStates.apply(state, result, false, selection.run.connected, "Reading Query Store...")) return
        val history = result.history
        if (history == null) {
            state.showEmpty(result.notes.joinToString("\n").ifBlank { "Query Store returned nothing." })
            return
        }
        summary.text = "<html>Query Store for QueryHash ${history.queryHash}: state ${history.state ?: "unknown"}" +
            (history.desiredState?.takeIf { it != history.state }?.let { " (desired $it)" } ?: "") +
            ", capture mode ${history.captureMode ?: "unknown"}. ${history.plans.size} plans." +
            (if (result.notes.isNotEmpty()) "<br>" + PlanStates.html(result.notes.joinToString("\n")) else "") + "</html>"

        plans.rowCount = 0
        history.plans.forEach { p ->
            plans.addRow(arrayOf<Any>(p.planId, p.queryId, if (p.isForced) "yes${p.forcingType?.let { " ($it)" } ?: ""}" else "no",
                if (p.isVariant) "yes" else "no", p.countExecutions ?: 0, ms(p.avgDurationUs), num(p.avgLogicalReads), num(p.avgRows),
                p.firstCompile?.take(19)?.replace('T', ' ') ?: "", p.lastExecution?.take(19)?.replace('T', ' ') ?: "",
                if (p.forceFailureCount > 0) "${p.forceFailureCount}: ${p.lastForceFailureReason ?: ""}" else "0"))
        }
        intervals.rowCount = 0
        history.intervals.forEach { i ->
            intervals.addRow(arrayOf<Any>(i.planId, i.start.take(19).replace('T', ' '), i.end.take(19).replace('T', ' '), i.executions, ms(i.avgDurationUs), num(i.avgLogicalReads)))
        }
        val hints = if (history.hints.isEmpty()) "No Query Store hints." else
            "Hints: " + history.hints.joinToString("; ") { "query ${it.queryId}: ${it.text}" + if (it.failureCount > 0) " (failed ${it.failureCount}x: ${it.lastFailureReason})" else "" }
        val variants = if (history.variants.isEmpty()) "No Parameter Sensitive Plan variants." else
            "Variants: " + history.variants.joinToString("; ") { "query ${it.variantQueryId} of parent ${it.parentQueryId} (dispatcher plan ${it.dispatcherPlanId})" }
        extras.text = "<html>${PlanStates.html(hints)}<br>${PlanStates.html(variants)}</html>"
        state.showContent()
    }

    private fun ms(us: Double?) = us?.let { String.format(Locale.ROOT, "%.3f", it / 1000) } ?: ""

    private fun num(value: Double?) = value?.let { String.format(Locale.ROOT, "%.1f", it) } ?: ""
}

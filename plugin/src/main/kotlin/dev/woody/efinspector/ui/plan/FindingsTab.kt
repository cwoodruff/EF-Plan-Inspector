package dev.woody.efinspector.ui.plan

import com.intellij.openapi.Disposable
import com.intellij.openapi.ui.ComboBox
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import dev.woody.efinspector.findings.Finding
import dev.woody.efinspector.findings.Findings
import dev.woody.efinspector.findings.FindingsInput
import dev.woody.efinspector.findings.PlanFacts
import dev.woody.efinspector.model.PlanState
import dev.woody.efinspector.protocol.PlanEntry
import dev.woody.efinspector.protocol.PlanLabel
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.ToolbarTab
import java.awt.BorderLayout
import javax.swing.JEditorPane

/** Rules over the plan XML. Each finding says what the plan shows and which values prove it. */
class FindingsTab(service: InspectorService, parent: Disposable) : ToolbarTab(service, parent, RequestKind.SNAPSHOT, autoRequest = false) {
    override val title = "Findings"

    private val plans = ComboBox<PlanItem>()
    private val hint = JBLabel().apply { foreground = UIUtil.getContextHelpForeground() }
    private val output = JEditorPane("text/html", "").apply {
        isEditable = false
        border = JBUI.Borders.empty(6)
    }
    private var updating = false
    private var lastKey: String? = null

    private data class PlanItem(val entry: PlanEntry, val text: String) {
        override fun toString() = text
    }

    init {
        toolbar.add(JBLabel("Plan:"))
        toolbar.add(plans)
        content.add(hint.apply { border = JBUI.Borders.empty(2, 6) }, BorderLayout.NORTH)
        content.add(JBScrollPane(output), BorderLayout.CENTER)
        plans.addActionListener {
            if (!updating) selection?.let { s -> render(s, s.run.plans[s.group.sqlHash]) }
        }
    }

    override fun updateToolbar(selection: Selection?) {}

    override fun render(selection: Selection, planState: PlanState?) {
        val snapshot = planState?.snapshot
        val available = buildList {
            snapshot?.plans?.let(::addAll)
            planState?.responses?.get(RequestKind.REPLAY)?.plans?.let(::addAll)
            planState?.responses?.get(RequestKind.COMPARE)?.plans?.filter { it.label == PlanLabel.FRESH_COMPILE }?.let(::addAll)
        }.filter { it.xml.isNotBlank() }
        if (available.isEmpty()) {
            if (!PlanStates.apply(state, snapshot, pending(planState), selection.run.connected, "Reading the plan from SQL Server...")) return
            state.showEmpty("No plan is available to analyze.")
            return
        }

        val previous = (plans.selectedItem as? PlanItem)?.entry
        updating = true
        plans.removeAllItems()
        available.forEach { plans.addItem(PlanItem(it, it.label + (it.statementText?.let { t -> "  " + t.take(50).replace('\n', ' ') } ?: ""))) }
        val chosen = available.firstOrNull { it == previous } ?: PlanFacts.preferred(available)
        plans.selectedItem = (0 until plans.itemCount).map { plans.getItemAt(it) }.firstOrNull { it.entry == chosen }
        updating = false
        val plan = chosen ?: return

        val parameters = selection.group.latest?.command?.parameters.orEmpty()
        val revealed = parameters.isNotEmpty() && parameters.none { it.masked }
        val runtime = if (revealed) parameters.associate { it.name to if (it.isNull) null else it.value } else emptyMap()
        hint.text = when {
            parameters.isEmpty() || revealed || plan.label == PlanLabel.ACTUAL_REPLAY || plan.label == PlanLabel.LAST_ACTUAL -> ""
            else -> "<html>Runtime values are hidden, so the compiled-versus-runtime rule can only use values inside an actual plan. " +
                "Reveal values in Settings, or use Replay in the Plan tab.</html>"
        }

        val key = "${plan.xml.hashCode()}:${runtime.hashCode()}"
        if (key == lastKey) {
            state.showContent()
            return
        }
        val findings = try {
            Findings.analyze(
                FindingsInput(
                    planXml = plan.xml,
                    planLabel = plan.label,
                    runtimeValues = runtime,
                    sql = selection.group.sql,
                    hasCacheRow = snapshot?.plans?.any { it.label == PlanLabel.CACHED } == true,
                ),
            )
        } catch (e: Exception) {
            state.showError("The plan could not be read: ${e.message}")
            return
        }
        lastKey = key
        output.text = renderHtml(plan, findings)
        output.caretPosition = 0
        state.showContent()
    }

    private fun renderHtml(plan: PlanEntry, findings: List<Finding>): String = buildString {
        append("<html><body style='font-family: sans-serif; font-size: 11pt'>")
        append("<p>Analyzed: <b>").append(esc(plan.label)).append("</b>. ").append(esc(PlanLabel.describe(plan.label))).append("</p>")
        if (findings.isEmpty()) append("<p>No findings in this plan.</p>")
        for (f in findings) {
            append("<h3>").append(esc(f.title)).append("</h3>")
            append("<p>").append(esc(f.detail)).append("</p>")
            append("<table cellpadding='2'>")
            for ((name, value) in f.evidence) append("<tr><td><i>").append(esc(name)).append("</i></td><td>").append(esc(value)).append("</td></tr>")
            append("</table>")
        }
        append("</body></html>")
    }

    private fun esc(text: String) = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
}

package dev.woody.efinspector.ui.plan

import com.intellij.openapi.Disposable
import com.intellij.ui.JBSplitter
import com.intellij.ui.components.JBLabel
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import dev.woody.efinspector.findings.PlanFacts
import dev.woody.efinspector.model.PlanState
import dev.woody.efinspector.protocol.PlanEntry
import dev.woody.efinspector.protocol.PlanLabel
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.ToolbarTab
import java.awt.BorderLayout
import javax.swing.JButton
import javax.swing.JPanel

/** The plan the app used beside a fresh compile for the latest runtime values. Needs the app running. */
class CompareTab(service: InspectorService, parent: Disposable) : ToolbarTab(service, parent, RequestKind.COMPARE, autoRequest = false) {
    override val title = "Compare"

    private val compile = JButton("Compile for the latest values")
    private val runtime = JBLabel().apply { foreground = UIUtil.getContextHelpForeground() }
    private val leftTitle = JBLabel()
    private val rightTitle = JBLabel()
    private val leftView = PlanView(parent)
    private val rightView = PlanView(parent)
    private val verdict = JBLabel()
    private var shown: Pair<String, String>? = null

    init {
        toolbar.add(compile)
        toolbar.add(runtime)
        compile.addActionListener { request() }
        fun side(title: JBLabel, view: PlanView) = JPanel(BorderLayout()).apply {
            title.border = JBUI.Borders.empty(4)
            add(title, BorderLayout.NORTH)
            add(view, BorderLayout.CENTER)
        }
        content.add(verdict.apply { border = JBUI.Borders.empty(4) }, BorderLayout.NORTH)
        content.add(JBSplitter(false, 0.5f).apply {
            firstComponent = side(leftTitle, leftView)
            secondComponent = side(rightTitle, rightView)
        }, BorderLayout.CENTER)
    }

    override fun updateToolbar(selection: Selection?) {
        val connected = selection?.run?.connected == true
        val pending = selection?.let { pending(it.run.plans[it.group.sqlHash]) } == true
        compile.isEnabled = connected && !pending
        compile.text = if (pending) "Compiling..." else "Compile for the latest values"
        compile.toolTipText = if (connected) "Compiles the statement fresh under SHOWPLAN_XML for the latest captured values. Nothing runs."
        else "The app has exited; the latest values only existed inside it."
        runtime.text = selection?.let(::runtimeText).orEmpty()
    }

    private fun runtimeText(selection: Selection): String {
        val parameters = selection.group.latest?.command?.parameters.orEmpty()
        if (parameters.isEmpty()) return "The statement has no parameters."
        if (parameters.any { it.masked }) return "Latest values are hidden here; the agent compiles with the real ones."
        return "Latest values: " + parameters.joinToString(", ") { "${it.name} = ${if (it.isNull) "NULL" else it.value}" }
    }

    override fun render(selection: Selection, planState: PlanState?) {
        val result = planState?.responses?.get(RequestKind.COMPARE)
        if (result == null) {
            when {
                pending(planState) -> state.showLoading("Compiling...")
                selection.run.connected -> state.showEmpty("Click Compile for the latest values to compare the plan the app used with a fresh compile.")
                else -> state.showEmpty("The app has exited. Compare needs the running app, because the latest values only exist inside it.")
            }
            return
        }
        if (!PlanStates.apply(state, result, false, selection.run.connected, "Compiling...")) return

        val fresh = result.plans.lastOrNull { it.label == PlanLabel.FRESH_COMPILE }
        val used = PlanFacts.preferred(result.plans.filter { it.label != PlanLabel.FRESH_COMPILE })
        if (fresh == null || used == null) {
            val missing = if (fresh == null) "a fresh compile" else "the plan the app used"
            state.showEmpty("SQL Server returned no $missing.\n\n" + result.notes.joinToString("\n"))
            return
        }
        leftTitle.text = describe("Plan the app used", used)
        rightTitle.text = describe("Fresh compile for the latest values", fresh)
        val usedHash = PlanFacts.queryPlanHash(used.xml)
        val freshHash = PlanFacts.queryPlanHash(fresh.xml)
        verdict.text = "<html>" + when {
            usedHash != null && usedHash == freshHash -> "Same plan shape (QueryPlanHash $usedHash). The latest values compile to the plan the app used."
            usedHash != null && freshHash != null ->
                "<b>Different plan shapes</b> (QueryPlanHash $usedHash against $freshHash). The latest values would get a different plan than the one in use. " +
                    "Operators used: ${PlanFacts.operators(used.xml).joinToString(", ")}. Fresh: ${PlanFacts.operators(fresh.xml).joinToString(", ")}."
            else -> "QueryPlanHash is missing from one of the plans."
        } + "</html>"
        if (shown != used.xml to fresh.xml) {
            shown = used.xml to fresh.xml
            leftView.show(used.xml)
            rightView.show(fresh.xml)
        }
        state.showContent()
    }

    private fun describe(caption: String, plan: PlanEntry): String {
        val values = PlanFacts.compiledValues(plan.xml).joinToString(", ") { "${it.name} = ${it.compiled}" }
        return "<html><b>$caption</b>: ${plan.label}" + (if (values.isNotEmpty()) "<br>Compiled for ${PlanStates.html(values)}" else "") + "</html>"
    }
}

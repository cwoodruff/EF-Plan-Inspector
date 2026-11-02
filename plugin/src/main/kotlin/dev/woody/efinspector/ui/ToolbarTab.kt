package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.util.ui.JBUI
import dev.woody.efinspector.model.PlanState
import dev.woody.efinspector.server.InspectorService
import java.awt.BorderLayout
import java.awt.FlowLayout
import javax.swing.JComponent
import javax.swing.JPanel

/**
 * A tab whose result comes from a request to the agent: a toolbar that stays visible, and a state panel
 * below it. The first time a statement is shown while its app runs, the request is sent automatically
 * when [autoRequest] is set.
 */
abstract class ToolbarTab(
    protected val service: InspectorService,
    parent: Disposable,
    private val kind: String,
    private val autoRequest: Boolean,
) : DetailTab {
    protected val content = JPanel(BorderLayout())
    protected val state = StatePanel(content, parent)
    protected val toolbar = JPanel(FlowLayout(FlowLayout.LEFT, 4, 2)).apply { border = JBUI.Borders.empty(2) }
    protected var selection: Selection? = null
    private val requested = HashSet<String>()

    final override val component: JComponent = JPanel(BorderLayout()).apply {
        add(toolbar, BorderLayout.NORTH)
        add(state, BorderLayout.CENTER)
    }

    protected fun request() {
        val s = selection ?: return
        service.request(s.run.id, kind, s.group.sqlHash)
    }

    protected fun pending(planState: PlanState?) = planState?.pending?.contains(kind) == true

    final override fun show(selection: Selection?) {
        this.selection = selection
        if (selection == null) {
            updateToolbar(null)
            state.showEmpty("Select a statement.")
            return
        }
        val planState = selection.run.plans[selection.group.sqlHash]
        val key = "${selection.run.id}:${selection.group.sqlHash}"
        if (autoRequest && selection.run.connected && planState?.responses?.get(kind) == null && !pending(planState) && requested.add(key)) {
            service.request(selection.run.id, kind, selection.group.sqlHash)
        }
        updateToolbar(selection)
        render(selection, selection.run.plans[selection.group.sqlHash])
    }

    protected abstract fun updateToolbar(selection: Selection?)

    protected abstract fun render(selection: Selection, planState: PlanState?)
}

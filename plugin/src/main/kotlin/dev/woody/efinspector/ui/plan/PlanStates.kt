package dev.woody.efinspector.ui.plan

import dev.woody.efinspector.model.PlanState
import dev.woody.efinspector.protocol.PlanResult
import dev.woody.efinspector.protocol.PlanStatus
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.StatePanel

/** Shared handling of a plan result's non-ok states, so every plan tab says the same thing. */
object PlanStates {
    fun stateOf(selection: Selection): PlanState? = selection.run.plans[selection.group.sqlHash]

    /** Shows the right state for a missing or failed result. Returns true when the caller should show content. */
    fun apply(panel: StatePanel, result: PlanResult?, waiting: Boolean, connected: Boolean, waitingText: String): Boolean {
        if (result == null) {
            when {
                waiting || connected -> panel.showLoading(waitingText)
                else -> panel.showEmpty("No plan was captured before the app exited.")
            }
            return false
        }
        val detail = listOfNotNull(result.message, result.notes.joinToString("\n").takeIf { it.isNotBlank() }).joinToString("\n\n")
        when (result.status) {
            PlanStatus.OK -> return true
            PlanStatus.NOT_LOCAL, PlanStatus.UNSUPPORTED -> panel.showUnsupported(detail)
            PlanStatus.PERMISSION, PlanStatus.ERROR, PlanStatus.REFUSED -> panel.showError(detail)
            PlanStatus.APP_EXITED, PlanStatus.NO_PLAN -> panel.showEmpty(detail)
            else -> panel.showError(detail.ifBlank { "Unknown result: ${result.status}" })
        }
        return false
    }

    fun html(text: String) = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\n", "<br>")
}

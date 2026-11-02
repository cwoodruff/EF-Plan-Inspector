package dev.woody.efinspector.ui

import dev.woody.efinspector.model.Run
import dev.woody.efinspector.model.StatementGroup
import javax.swing.JComponent

/** What the right-hand tabs show: one statement group in one run. */
data class Selection(val run: Run, val group: StatementGroup)

/** A tab on the right side of the tool window. Every tab handles its own empty, loading, error and unsupported states. */
interface DetailTab {
    val title: String
    val component: JComponent

    /** Called on the EDT whenever the selection or its data changes. */
    fun show(selection: Selection?)
}

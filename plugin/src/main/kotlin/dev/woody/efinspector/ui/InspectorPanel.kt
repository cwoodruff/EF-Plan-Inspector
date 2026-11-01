package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Disposer
import com.intellij.ui.components.JBCheckBox
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBList
import com.intellij.ui.components.JBScrollPane
import com.intellij.util.ui.JBUI
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.settings.InspectorProjectSettings
import java.awt.BorderLayout
import java.awt.FlowLayout
import java.util.concurrent.atomic.AtomicBoolean
import javax.swing.DefaultListModel
import javax.swing.JButton
import javax.swing.JPanel

/** Milestone 0 view: the raw SQL text of every captured command, newest first. */
class InspectorPanel(private val project: Project, parent: Disposable) : JPanel(BorderLayout()), Disposable {
    private val service = InspectorService.getInstance(project)
    private val status = JBLabel(service.status)
    private val model = DefaultListModel<String>()
    private val refreshQueued = AtomicBoolean(false)
    private val storeListener: () -> Unit = { queueRefresh() }
    private val statusListener: () -> Unit = { queueRefresh() }

    init {
        Disposer.register(parent, this)

        val enabled = JBCheckBox("Inject into Run and Debug", InspectorProjectSettings.getInstance(project).enabled)
        enabled.addActionListener { InspectorProjectSettings.getInstance(project).enabled = enabled.isSelected }
        val clear = JButton("Clear")
        clear.addActionListener { service.store.clear() }

        val top = JPanel(BorderLayout())
        top.add(JPanel(FlowLayout(FlowLayout.LEFT)).apply {
            add(enabled)
            add(clear)
        }, BorderLayout.NORTH)
        status.border = JBUI.Borders.empty(2, 6)
        top.add(status, BorderLayout.SOUTH)

        add(top, BorderLayout.NORTH)
        add(JBScrollPane(JBList(model)), BorderLayout.CENTER)

        service.store.addListener(storeListener)
        service.addStatusListener(statusListener)
        refresh()
    }

    private fun queueRefresh() {
        if (refreshQueued.compareAndSet(false, true)) {
            ApplicationManager.getApplication().invokeLater({
                refreshQueued.set(false)
                refresh()
            }, { project.isDisposed })
        }
    }

    private fun refresh() {
        status.text = service.status
        val lines = service.store.read {
            service.store.snapshot().flatMap { run -> run.commands.map { "${run.label}  ${it.sql.replace('\n', ' ')}" } }
        }
        model.clear()
        lines.asReversed().forEach(model::addElement)
    }

    override fun dispose() {
        service.store.removeListener(storeListener)
        service.removeStatusListener(statusListener)
    }
}

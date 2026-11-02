package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.ui.JBSplitter
import com.intellij.openapi.util.Disposer
import com.intellij.ui.SearchTextField
import com.intellij.ui.components.JBCheckBox
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.components.JBTabbedPane
import com.intellij.ui.table.JBTable
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import dev.woody.efinspector.model.Run
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.settings.InspectorConfigurable
import dev.woody.efinspector.settings.InspectorProjectSettings
import java.awt.BorderLayout
import java.awt.FlowLayout
import java.util.concurrent.atomic.AtomicBoolean
import javax.swing.DefaultComboBoxModel
import javax.swing.JButton
import javax.swing.JPanel
import javax.swing.ListSelectionModel
import javax.swing.event.DocumentEvent
import javax.swing.table.DefaultTableCellRenderer
import javax.swing.table.TableRowSorter

/** The "EF Plan Inspector" tool window: runs and statements on the left, detail tabs on the right. */
class InspectorPanel(private val project: Project, parent: Disposable) : JPanel(BorderLayout()), Disposable {
    private val service = InspectorService.getInstance(project)
    private val status = JBLabel(service.status)
    private val runInfo = JBLabel()
    private val runs = ComboBox<RunItem>()
    private val filter = SearchTextField(false)
    private val model = GroupTableModel()
    private val table = JBTable(model)
    private val tabs: List<DetailTab>
    private val tabbedPane = JBTabbedPane()
    private val refreshQueued = AtomicBoolean(false)
    private val storeListener: () -> Unit = { queueRefresh() }
    private var updatingRuns = false
    private var selectedRunId: Int? = null
    private var followLatest = true
    private var selectedHash: String? = null

    private data class RunItem(val id: Int, val label: String) {
        override fun toString() = label
    }

    init {
        Disposer.register(parent, this)
        tabs = DetailTabs.create(project, this)
        tabs.forEach { tabbedPane.addTab(it.title, it.component) }
        tabbedPane.addChangeListener { showSelection() }

        val enabled = JBCheckBox("Inject into Run and Debug", InspectorProjectSettings.getInstance(project).enabled)
        enabled.addActionListener { InspectorProjectSettings.getInstance(project).enabled = enabled.isSelected }
        val clear = JButton("Clear")
        clear.addActionListener { service.store.clear() }
        val settings = JButton("Settings")
        settings.addActionListener { ShowSettingsUtil.getInstance().showSettingsDialog(project, InspectorConfigurable::class.java) }

        runs.addActionListener {
            if (updatingRuns) return@addActionListener
            val item = runs.selectedItem as? RunItem
            selectedRunId = item?.id
            followLatest = runs.selectedIndex == 0
            refresh()
        }
        filter.addDocumentListener(object : com.intellij.ui.DocumentAdapter() {
            override fun textChanged(e: DocumentEvent) = refresh()
        })
        filter.textEditor.emptyText.text = "Filter by SQL or source"

        val toolbar = JPanel(FlowLayout(FlowLayout.LEFT, 6, 2)).apply {
            add(enabled)
            add(JBLabel("Run:"))
            add(runs)
            add(filter)
            add(clear)
            add(settings)
        }
        status.border = JBUI.Borders.empty(0, 8, 2, 8)
        runInfo.border = JBUI.Borders.empty(0, 8, 4, 8)
        runInfo.foreground = UIUtil.getContextHelpForeground()
        val top = JPanel(BorderLayout()).apply {
            add(toolbar, BorderLayout.NORTH)
            add(status, BorderLayout.CENTER)
            add(runInfo, BorderLayout.SOUTH)
        }

        table.selectionModel.selectionMode = ListSelectionModel.SINGLE_SELECTION
        table.rowSorter = TableRowSorter(model)
        table.emptyText.text = "No statements captured yet. Start the app with Run or Debug."
        val duration = object : DefaultTableCellRenderer() {
            override fun setValue(value: Any?) {
                text = (value as? Double)?.let(Format::ms) ?: ""
                horizontalAlignment = RIGHT
            }
        }
        listOf(2, 3, 4).forEach { table.columnModel.getColumn(it).cellRenderer = duration }
        table.columnModel.getColumn(0).preferredWidth = 420
        table.selectionModel.addListSelectionListener { e ->
            if (!e.valueIsAdjusting) {
                val row = table.selectedRow
                if (row >= 0) selectedHash = model.rowAt(table.convertRowIndexToModel(row))?.sqlHash
                showSelection()
            }
        }

        val splitter = JBSplitter(false, 0.5f).apply {
            firstComponent = JBScrollPane(table)
            secondComponent = tabbedPane
        }
        add(top, BorderLayout.NORTH)
        add(splitter, BorderLayout.CENTER)

        service.store.addListener(storeListener)
        service.addStatusListener(storeListener)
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

    private fun currentRun(all: List<Run>): Run? =
        if (followLatest) all.lastOrNull() else all.find { it.id == selectedRunId } ?: all.lastOrNull()

    private fun refresh() {
        status.text = service.status
        val all = service.store.snapshot()

        updatingRuns = true
        val items = listOf(RunItem(-1, "Latest run")) + all.reversed().map { RunItem(it.id, it.label) }
        val previous = runs.selectedItem as? RunItem
        runs.model = DefaultComboBoxModel(items.toTypedArray())
        runs.selectedItem = if (followLatest) items.first() else items.find { it.id == previous?.id } ?: items.first()
        updatingRuns = false

        val run = currentRun(all)
        service.store.read {
            model.update(run?.groups?.values?.toList().orEmpty(), filter.text)
            runInfo.text = run?.let(::describe) ?: ""
        }
        restoreSelection()
        showSelection()
    }

    private fun describe(run: Run): String = buildList {
        add("${run.groups.size} statements, ${run.commandCount} commands")
        if (run.dropped > 0) add("${run.dropped} events dropped by the agent because the app produced them faster than they could be sent")
        if (run.evictedGroups > 0) add("${run.evictedGroups} older statements removed to stay under the limit")
        run.disabledReason?.let { add("agent turned itself off: $it") }
    }.joinToString(". ") + "."

    private fun restoreSelection() {
        val hash = selectedHash ?: return
        val index = model.indexOf(hash)
        if (index >= 0) {
            val view = table.convertRowIndexToView(index)
            if (view >= 0 && table.selectedRow != view) table.selectionModel.setSelectionInterval(view, view)
        }
    }

    private fun showSelection() {
        val run = currentRun(service.store.snapshot())
        val tab = tabs.getOrNull(tabbedPane.selectedIndex) ?: return
        // Tabs read the group's executions, which agent threads append to, so they render under the store lock.
        service.store.read {
            val group = selectedHash?.let { run?.groups?.get(it) }
            tab.show(if (run != null && group != null) Selection(run, group) else null)
        }
    }

    override fun dispose() {
        service.store.removeListener(storeListener)
        service.removeStatusListener(storeListener)
    }
}

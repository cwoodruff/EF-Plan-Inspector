package dev.woody.efinspector.ui.plan

import com.intellij.openapi.Disposable
import com.intellij.openapi.ui.ComboBox
import com.intellij.ui.JBSplitter
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.table.JBTable
import com.intellij.util.ui.FormBuilder
import com.intellij.util.ui.JBUI
import dev.woody.efinspector.model.PlanState
import dev.woody.efinspector.protocol.RequestKind
import dev.woody.efinspector.protocol.TableInfo
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.Selection
import dev.woody.efinspector.ui.ToolbarTab
import java.awt.BorderLayout
import javax.swing.JButton
import javax.swing.table.DefaultTableModel

/** Indexes, statistics age, row counts and modification counters for the tables in the plan. */
class TablesTab(service: InspectorService, parent: Disposable) : ToolbarTab(service, parent, RequestKind.TABLES, autoRequest = true) {
    override val title = "Tables"

    private val refresh = JButton("Refresh")
    private val tables = ComboBox<TableItem>()
    private val summary = JBLabel()
    private val indexes = model("Index", "Type", "Unique", "Key columns", "Included columns", "Filter", "Seeks", "Scans", "Lookups", "Updates")
    private val statistics = model("Statistics", "Last updated", "Rows", "Rows sampled", "Modifications since update", "Steps", "Created by")
    private var updating = false
    private var current: List<TableInfo> = emptyList()

    private data class TableItem(val table: TableInfo) {
        override fun toString() = "${table.schema}.${table.name}"
    }

    init {
        toolbar.add(JBLabel("Table:"))
        toolbar.add(tables)
        toolbar.add(refresh)
        refresh.addActionListener { request() }
        tables.addActionListener { if (!updating) showTable() }
        content.add(summary.apply { border = JBUI.Borders.empty(4) }, BorderLayout.NORTH)
        content.add(JBSplitter(true, 0.5f).apply {
            firstComponent = FormBuilder.createFormBuilder().addLabeledComponentFillVertically("Indexes", JBScrollPane(JBTable(indexes))).panel
            secondComponent = FormBuilder.createFormBuilder().addLabeledComponentFillVertically("Statistics", JBScrollPane(JBTable(statistics))).panel
        }, BorderLayout.CENTER)
    }

    private fun model(vararg columns: String) = object : DefaultTableModel(columns, 0) {
        override fun isCellEditable(row: Int, column: Int) = false
    }

    override fun updateToolbar(selection: Selection?) {
        val connected = selection?.run?.connected == true
        val pending = selection?.let { pending(it.run.plans[it.group.sqlHash]) } == true
        refresh.isEnabled = connected && !pending
        refresh.toolTipText = if (connected) "Read table data again." else "The app has exited; table data is read through it."
    }

    override fun render(selection: Selection, planState: PlanState?) {
        val result = planState?.responses?.get(RequestKind.TABLES)
        if (result == null) {
            when {
                pending(planState) -> state.showLoading("Reading indexes and statistics...")
                else -> state.showEmpty("Table data is read while the app runs. Run the app again to see it.")
            }
            return
        }
        if (!PlanStates.apply(state, result, false, selection.run.connected, "Reading indexes and statistics...")) return
        current = result.tables.orEmpty()
        if (current.isEmpty()) {
            state.showEmpty(result.notes.joinToString("\n").ifBlank { "The plan reads no user tables." })
            return
        }
        val previous = (tables.selectedItem as? TableItem)?.table
        updating = true
        tables.removeAllItems()
        current.forEach { tables.addItem(TableItem(it)) }
        tables.selectedItem = (0 until tables.itemCount).map { tables.getItemAt(it) }
            .firstOrNull { it.table.schema == previous?.schema && it.table.name == previous.name } ?: tables.getItemAt(0)
        updating = false
        showTable()
        state.showContent()
    }

    private fun showTable() {
        val table = (tables.selectedItem as? TableItem)?.table ?: return
        summary.text = "<html><b>${PlanStates.html(table.database)}.${PlanStates.html(table.schema)}.${PlanStates.html(table.name)}</b>" +
            (table.rowCount?.let { ": $it rows" } ?: "") + (table.error?.let { "<br>${PlanStates.html(it)}" } ?: "") +
            "<br>Usage counts come from sys.dm_db_index_usage_stats and reset when SQL Server restarts.</html>"
        indexes.rowCount = 0
        table.indexes.forEach { i ->
            indexes.addRow(arrayOf<Any>(i.name ?: "(heap)", i.type + if (i.isPrimaryKey) ", primary key" else "", if (i.isUnique) "yes" else "no",
                i.keyColumns.orEmpty(), i.includedColumns.orEmpty(), i.filter.orEmpty(), i.seeks ?: 0, i.scans ?: 0, i.lookups ?: 0, i.updates ?: 0))
        }
        statistics.rowCount = 0
        table.statistics.forEach { s ->
            statistics.addRow(arrayOf<Any>(s.name, s.lastUpdated?.replace('T', ' ') ?: "never", s.rows ?: "", s.rowsSampled ?: "",
                s.modificationCounter ?: "", s.steps ?: "", when { s.autoCreated -> "auto"; s.userCreated -> "user"; else -> "index" }))
        }
    }
}

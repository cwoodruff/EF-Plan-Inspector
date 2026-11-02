package dev.woody.efinspector.ui

import dev.woody.efinspector.model.StatementGroup
import javax.swing.table.AbstractTableModel

/** One row per statement group. Values are copied when the store changes, so painting never takes the lock. */
class GroupTableModel : AbstractTableModel() {
    data class Row(
        val sqlHash: String,
        val sql: String,
        val count: Int,
        val totalMs: Double,
        val maxMs: Double,
        val lastMs: Double,
        val rows: Int?,
        val source: String,
        val flags: String,
    )

    private var rows: List<Row> = emptyList()

    fun update(groups: Collection<StatementGroup>, filter: String) {
        val needle = filter.trim()
        rows = groups
            .map { g ->
                val frame = g.sourceFrame
                Row(
                    sqlHash = g.sqlHash,
                    sql = Format.oneLine(g.sql),
                    count = g.count,
                    totalMs = g.totalMs,
                    maxMs = g.maxMs,
                    lastMs = g.lastMs,
                    rows = g.lastRows,
                    source = frame?.let { "${Format.fileName(it.file)}:${it.line}" + if (it.approximate) " (approx.)" else "" } ?: "",
                    flags = listOfNotNull(
                        "N+1?".takeIf { g.possibleNPlusOne },
                        "error".takeIf { g.errors > 0 },
                    ).joinToString(", "),
                )
            }
            .filter { needle.isEmpty() || it.sql.contains(needle, ignoreCase = true) || it.source.contains(needle, ignoreCase = true) }
        fireTableDataChanged()
    }

    fun rowAt(index: Int): Row? = rows.getOrNull(index)

    fun indexOf(sqlHash: String): Int = rows.indexOfFirst { it.sqlHash == sqlHash }

    override fun getRowCount() = rows.size

    override fun getColumnCount() = COLUMNS.size

    override fun getColumnName(column: Int) = COLUMNS[column]

    override fun getColumnClass(column: Int): Class<*> = when (column) {
        1 -> Integer::class.java
        2, 3, 4 -> java.lang.Double::class.java
        5 -> Integer::class.java
        else -> String::class.java
    }

    override fun getValueAt(rowIndex: Int, columnIndex: Int): Any? {
        val row = rows[rowIndex]
        return when (columnIndex) {
            0 -> row.sql
            1 -> row.count
            2 -> row.totalMs
            3 -> row.maxMs
            4 -> row.lastMs
            5 -> row.rows
            6 -> row.source
            else -> row.flags
        }
    }

    companion object {
        val COLUMNS = listOf("SQL", "Count", "Total", "Max", "Last", "Rows", "Source", "Flags")
    }
}

package dev.woody.efinspector.ui

import java.util.Locale

object Format {
    fun ms(value: Double): String = when {
        value >= 1000 -> String.format(Locale.ROOT, "%.2f s", value / 1000)
        value >= 10 -> String.format(Locale.ROOT, "%.0f ms", value)
        else -> String.format(Locale.ROOT, "%.2f ms", value)
    }

    /** First line of SQL with whitespace collapsed, for table cells. */
    fun oneLine(sql: String, max: Int = 400): String {
        val collapsed = sql.replace(Regex("\\s+"), " ").trim()
        return if (collapsed.length > max) collapsed.substring(0, max) + "..." else collapsed
    }

    fun fileName(path: String): String = path.substringAfterLast('/').substringAfterLast('\\')
}

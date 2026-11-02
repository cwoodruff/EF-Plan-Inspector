package dev.woody.efinspector.findings

import dev.woody.efinspector.findings.ShowplanXml.attr
import dev.woody.efinspector.findings.ShowplanXml.child
import dev.woody.efinspector.findings.ShowplanXml.children
import dev.woody.efinspector.findings.ShowplanXml.describe
import dev.woody.efinspector.findings.ShowplanXml.descendants
import dev.woody.efinspector.findings.ShowplanXml.enclosingRelOp
import dev.woody.efinspector.findings.ShowplanXml.number
import org.w3c.dom.Document
import org.w3c.dom.Element
import java.util.Locale

enum class FindingKind {
    COMPILED_VS_RUNTIME, WARNING, MISSING_INDEX, MEMORY_GRANT, ROW_ESTIMATE, OPTIMIZER_TIMEOUT, NO_CACHE_STATS
}

/** One thing the plan shows, with the values that prove it. Findings never guess at causes the plan can't support. */
data class Finding(
    val kind: FindingKind,
    val title: String,
    val detail: String,
    val evidence: List<Pair<String, String>>,
    val operator: String? = null,
)

/** What the rules look at besides the plan itself. */
data class FindingsInput(
    val planXml: String,
    val planLabel: String,
    /** Latest captured runtime values by parameter name, when values are revealed. */
    val runtimeValues: Map<String, String?> = emptyMap(),
    val sql: String = "",
    /** False when the plan cache has no row for the statement. */
    val hasCacheRow: Boolean = true,
)

object Findings {
    const val GRANT_MIN_KB = 1024.0
    const val GRANT_USED_RATIO = 0.25
    const val ESTIMATE_FACTOR = 10.0
    const val ESTIMATE_MIN_ROWS = 10.0

    fun analyze(input: FindingsInput): List<Finding> {
        val doc = ShowplanXml.parse(input.planXml)
        return buildList {
            addAll(compiledVsRuntime(doc, input))
            addAll(warnings(doc))
            addAll(missingIndexes(doc))
            addAll(memoryGrant(doc))
            addAll(rowEstimates(doc))
            addAll(optimizerTimeout(doc))
            addAll(noCacheStats(input))
        }
    }

    /** Compiled value differs from the runtime value, with root row estimate against actual when both exist. */
    fun compiledVsRuntime(doc: Document, input: FindingsInput): List<Finding> {
        val findings = ArrayList<Finding>()
        for (statement in doc.descendants("StmtSimple")) {
            val plan = statement.child("QueryPlan") ?: continue
            val params = plan.child("ParameterList")?.children("ColumnReference").orEmpty()
            for (p in params) {
                val name = p.attr("Column") ?: continue
                val compiled = p.attr("ParameterCompiledValue") ?: continue
                val runtimeInPlan = p.attr("ParameterRuntimeValue")
                val runtime = runtimeInPlan ?: input.runtimeValues[name]?.let { literalOf(it, compiled) } ?: continue
                if (normalize(compiled) == normalize(runtime)) continue
                val evidence = mutableListOf(
                    "Parameter" to name,
                    "Compiled for" to compiled,
                    "Runtime value" to runtime + if (runtimeInPlan == null) " (latest captured)" else " (in the plan)",
                )
                // Compute Scalar roots often carry no runtime counters; use the first operator down the tree that does.
                val root = plan.child("RelOp")?.let(::firstWithCounters)
                val estimate = root?.number("EstimateRows")
                val actual = root?.let(::actualRows)
                if (estimate != null && actual != null) {
                    evidence += "Top operator" to (describe(root) ?: "")
                    evidence += "Root estimated rows" to fmt(estimate)
                    evidence += "Root actual rows" to fmt(actual)
                }
                findings += Finding(
                    FindingKind.COMPILED_VS_RUNTIME,
                    "Plan compiled for a different value",
                    "The plan was compiled for $name = $compiled, but the runtime value is $runtime. " +
                        "Row estimates in the plan are based on the compiled value.",
                    evidence,
                )
            }
        }
        return findings
    }

    /** Every child of a Warnings element, and its flag attributes, such as spills, converts and missing join predicates. */
    fun warnings(doc: Document): List<Finding> {
        val findings = ArrayList<Finding>()
        for (warnings in doc.descendants("Warnings")) {
            val operator = describe(warnings.enclosingRelOp())
            for (i in 0 until warnings.attributes.length) {
                val a = warnings.attributes.item(i)
                if (a.nodeValue.equals("true", ignoreCase = true) || a.nodeValue == "1") {
                    findings += Finding(
                        FindingKind.WARNING, warningTitle(a.nodeName),
                        "SQL Server reported ${a.nodeName} on ${operator ?: "the statement"}.",
                        listOf("Warning" to a.nodeName) + listOfNotNull(operator?.let { "Operator" to it }),
                        operator,
                    )
                }
            }
            var node = warnings.firstChild
            while (node != null) {
                if (node is Element) findings += warningElement(node, operator)
                node = node.nextSibling
            }
        }
        return findings
    }

    private fun warningElement(e: Element, operator: String?): Finding {
        val name = e.localName
        val evidence = mutableListOf("Warning" to name)
        operator?.let { evidence += "Operator" to it }
        for (i in 0 until e.attributes.length) {
            val a = e.attributes.item(i)
            if (!a.nodeName.startsWith("xmlns")) evidence += a.nodeName to a.nodeValue
        }
        val columns = e.descendants("ColumnReference").mapNotNull { c ->
            listOfNotNull(c.attr("Table"), c.attr("Column")).joinToString(".").takeIf { it.isNotEmpty() }
        }
        if (columns.isNotEmpty()) evidence += "Columns" to columns.joinToString(", ")
        val detail = when (name) {
            "SpillToTempDb" -> "Data spilled to tempdb on ${operator ?: "an operator"} because its memory grant was too small for the rows it received."
            "PlanAffectingConvert" -> "An implicit or explicit conversion may affect ${e.getAttribute("ConvertIssue").lowercase(Locale.ROOT).ifEmpty { "the plan" }}: ${e.getAttribute("Expression")}."
            "ColumnsWithNoStatistics" -> "The optimizer had no statistics for these columns, so its estimates for them are guesses."
            "NoJoinPredicate" -> "A join has no join predicate, so every row of one input matches every row of the other."
            "MemoryGrantWarning" -> "SQL Server reported a memory grant problem: ${e.getAttribute("GrantWarningKind")}."
            else -> "SQL Server reported $name on ${operator ?: "the statement"}."
        }
        return Finding(FindingKind.WARNING, warningTitle(name), detail, evidence, operator)
    }

    private fun warningTitle(name: String) = when (name) {
        "SpillToTempDb", "SortSpillDetails", "HashSpillDetails", "ExchangeSpillDetails" -> "Spill to tempdb"
        "PlanAffectingConvert" -> "Conversion affects the plan"
        "ColumnsWithNoStatistics" -> "Columns without statistics"
        "NoJoinPredicate" -> "No join predicate"
        "UnmatchedIndexes" -> "Unmatched indexes"
        "MemoryGrantWarning" -> "Memory grant warning"
        "WaitForMemoryGrant" -> "Waited for a memory grant"
        else -> "Warning: $name"
    }

    /** Missing index suggestions, shown as suggestions, not recommendations. */
    fun missingIndexes(doc: Document): List<Finding> = doc.descendants("MissingIndexGroup").flatMap { group ->
        group.children("MissingIndex").map { index ->
            val table = listOfNotNull(index.attr("Database"), index.attr("Schema"), index.attr("Table")).joinToString(".")
            val columnsBy = index.children("ColumnGroup").associate { g ->
                g.getAttribute("Usage") to g.children("Column").joinToString(", ") { it.getAttribute("Name") }
            }
            val evidence = buildList {
                add("Table" to table)
                group.attr("Impact")?.let { add("Estimated impact" to "$it%") }
                columnsBy["EQUALITY"]?.let { add("Equality columns" to it) }
                columnsBy["INEQUALITY"]?.let { add("Inequality columns" to it) }
                columnsBy["INCLUDE"]?.let { add("Include columns" to it) }
            }
            Finding(
                FindingKind.MISSING_INDEX,
                "Missing index suggestion",
                "The optimizer suggests an index on $table. This is a hint from one compile of one query, not a recommendation: " +
                    "check it against existing indexes and the rest of the workload before creating it.",
                evidence,
            )
        }
    }

    /** Memory grant well above the memory actually used. Needs an actual plan. */
    fun memoryGrant(doc: Document): List<Finding> = doc.descendants("MemoryGrantInfo").mapNotNull { info ->
        val granted = info.number("GrantedMemory") ?: return@mapNotNull null
        val used = info.number("MaxUsedMemory") ?: return@mapNotNull null
        if (granted < GRANT_MIN_KB || used > granted * GRANT_USED_RATIO) return@mapNotNull null
        Finding(
            FindingKind.MEMORY_GRANT,
            "Memory grant well above use",
            "The query was granted ${fmt(granted)} KB but used at most ${fmt(used)} KB. " +
                "The rule flags grants of at least ${fmt(GRANT_MIN_KB)} KB where use stays under ${(GRANT_USED_RATIO * 100).toInt()}%.",
            listOfNotNull(
                "Granted KB" to fmt(granted),
                "Max used KB" to fmt(used),
                info.number("RequestedMemory")?.let { "Requested KB" to fmt(it) },
            ),
        )
    }

    /** Operators whose estimated rows are off from actual rows by 10x or more. Needs an actual plan. */
    fun rowEstimates(doc: Document): List<Finding> = doc.descendants("RelOp").mapNotNull { op ->
        val actual = actualRows(op) ?: return@mapNotNull null
        val executions = actualExecutions(op) ?: 1.0
        val perExecution = op.number("EstimateRows") ?: return@mapNotNull null
        val estimate = perExecution * maxOf(executions, 1.0)
        val high = maxOf(estimate, actual)
        val low = maxOf(minOf(estimate, actual), 1.0)
        if (high < ESTIMATE_MIN_ROWS || high / low < ESTIMATE_FACTOR) return@mapNotNull null
        val operator = describe(op)
        Finding(
            FindingKind.ROW_ESTIMATE,
            if (actual > estimate) "Far more rows than estimated" else "Far fewer rows than estimated",
            "$operator estimated ${fmt(estimate)} rows and produced ${fmt(actual)}, off by ${fmt(high / low)}x.",
            listOf(
                "Operator" to (operator ?: ""),
                "Estimated rows (all executions)" to fmt(estimate),
                "Actual rows" to fmt(actual),
                "Executions" to fmt(executions),
            ),
            operator,
        )
    }

    /** The optimizer stopped searching early because it ran out of time or memory. */
    fun optimizerTimeout(doc: Document): List<Finding> = doc.descendants("StmtSimple").mapNotNull { s ->
        val reason = s.attr("StatementOptmEarlyAbortReason") ?: return@mapNotNull null
        if (reason != "TimeOut" && reason != "MemoryLimitExceeded") return@mapNotNull null
        Finding(
            FindingKind.OPTIMIZER_TIMEOUT,
            if (reason == "TimeOut") "Optimizer timed out" else "Optimizer ran out of memory",
            "The optimizer stopped early (StatementOptmEarlyAbortReason = $reason) and used the best plan found so far.",
            listOfNotNull("StatementOptmEarlyAbortReason" to reason, s.attr("StatementOptmLevel")?.let { "StatementOptmLevel" to it }),
        )
    }

    /** OPTION (RECOMPILE) or a missing cache row: why the Stats tab has nothing. */
    fun noCacheStats(input: FindingsInput): List<Finding> {
        val recompile = Regex("OPTION\\s*\\([^)]*\\bRECOMPILE\\b", RegexOption.IGNORE_CASE).containsMatchIn(input.sql)
        return when {
            recompile -> listOf(
                Finding(
                    FindingKind.NO_CACHE_STATS,
                    "OPTION (RECOMPILE): no plan cache stats",
                    "The statement uses OPTION (RECOMPILE). SQL Server compiles it on every execution and doesn't keep the plan in the " +
                        "plan cache, so sys.dm_exec_query_stats has no row for it. Query Store still records it.",
                    listOf("Hint" to "OPTION (RECOMPILE)", "Plan shown" to input.planLabel),
                ),
            )
            !input.hasCacheRow -> listOf(
                Finding(
                    FindingKind.NO_CACHE_STATS,
                    "No plan cache row",
                    "The plan cache has no entry for this statement, so there are no cache stats. The plan shown is a ${input.planLabel}.",
                    listOf("Plan shown" to input.planLabel),
                ),
            )
            else -> emptyList()
        }
    }

    private fun firstWithCounters(op: Element): Element? {
        var current: Element? = op
        while (current != null) {
            if (actualRows(current) != null) return current
            current = current.descendants("RelOp").firstOrNull()
        }
        return null
    }

    internal fun actualRows(op: Element): Double? {
        val counters = op.child("RunTimeInformation")?.children("RunTimeCountersPerThread").orEmpty()
        if (counters.isEmpty()) return null
        return counters.sumOf { it.number("ActualRows") ?: 0.0 }
    }

    private fun actualExecutions(op: Element): Double? {
        val counters = op.child("RunTimeInformation")?.children("RunTimeCountersPerThread").orEmpty()
        if (counters.isEmpty()) return null
        return counters.sumOf { it.number("ActualExecutions") ?: 0.0 }
    }

    /** A captured value written the way showplan writes values, so the two compare: N'text' or (42). */
    internal fun literalOf(value: String, compiledExample: String): String = when {
        compiledExample.startsWith("N'") -> "N'" + value.replace("'", "''") + "'"
        compiledExample.startsWith("'") -> "'" + value.replace("'", "''") + "'"
        compiledExample.startsWith("(") -> "($value)"
        else -> value
    }

    internal fun normalize(literal: String): String {
        var text = literal.trim()
        while (text.startsWith("(") && text.endsWith(")")) text = text.substring(1, text.length - 1).trim()
        if (text.startsWith("N'") && text.endsWith("'")) text = text.substring(2, text.length - 1).replace("''", "'")
        else if (text.startsWith("'") && text.endsWith("'") && text.length >= 2) text = text.substring(1, text.length - 1).replace("''", "'")
        return text
    }

    private fun fmt(value: Double): String =
        if (value == Math.floor(value) && value < 1e15) value.toLong().toString() else String.format(Locale.ROOT, "%.2f", value)
}

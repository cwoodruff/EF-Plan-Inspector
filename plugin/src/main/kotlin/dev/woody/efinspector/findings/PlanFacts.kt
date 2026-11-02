package dev.woody.efinspector.findings

import dev.woody.efinspector.findings.ShowplanXml.attr
import dev.woody.efinspector.findings.ShowplanXml.child
import dev.woody.efinspector.findings.ShowplanXml.children
import dev.woody.efinspector.findings.ShowplanXml.descendants
import dev.woody.efinspector.protocol.PlanEntry
import dev.woody.efinspector.protocol.PlanLabel

/** Small facts read from plan XML for display. */
object PlanFacts {
    data class CompiledValue(val name: String, val compiled: String?, val runtime: String?)

    fun compiledValues(xml: String): List<CompiledValue> = runCatching {
        ShowplanXml.parse(xml).descendants("StmtSimple").flatMap { s ->
            s.child("QueryPlan")?.child("ParameterList")?.children("ColumnReference").orEmpty().map {
                CompiledValue(it.attr("Column").orEmpty(), it.attr("ParameterCompiledValue"), it.attr("ParameterRuntimeValue"))
            }
        }.distinctBy { it.name }
    }.getOrDefault(emptyList())

    fun queryPlanHash(xml: String): String? = runCatching {
        ShowplanXml.parse(xml).descendants("StmtSimple").firstNotNullOfOrNull { it.attr("QueryPlanHash") }
    }.getOrNull()

    fun operators(xml: String): List<String> = runCatching {
        ShowplanXml.parse(xml).descendants("RelOp").map { it.getAttribute("PhysicalOp") }.distinct()
    }.getOrDefault(emptyList())

    /** Which plan to analyze first: actual plans carry the most evidence. */
    fun preferred(plans: List<PlanEntry>): PlanEntry? {
        val order = listOf(PlanLabel.ACTUAL_REPLAY, PlanLabel.LAST_ACTUAL, PlanLabel.CACHED, PlanLabel.QUERY_STORE, PlanLabel.FRESH_COMPILE)
        return plans.filter { it.xml.isNotBlank() }.minByOrNull { order.indexOf(it.label).let { i -> if (i < 0) order.size else i } }
    }
}

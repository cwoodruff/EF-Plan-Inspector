package dev.woody.efinspector

import dev.woody.efinspector.findings.FindingKind
import dev.woody.efinspector.findings.Findings
import dev.woody.efinspector.findings.FindingsInput
import dev.woody.efinspector.findings.ShowplanXml
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.assertThrows
import org.xml.sax.SAXParseException
import java.nio.charset.Charset
import java.nio.file.Files

class FindingsTest {
    /** Reads a .sqlplan the way SSMS may have saved it: UTF-8 or UTF-16, with or without a BOM. */
    private fun plan(path: String): String {
        val bytes = Files.readAllBytes(Fixtures.repoRoot.resolve("plugin/src/test/resources/plans/$path"))
        val charset = when {
            bytes.size >= 2 && bytes[0] == 0xFF.toByte() && bytes[1] == 0xFE.toByte() -> Charsets.UTF_16LE
            bytes.size >= 2 && bytes[0] == 0xFE.toByte() && bytes[1] == 0xFF.toByte() -> Charsets.UTF_16BE
            bytes.size >= 2 && bytes[1] == 0.toByte() -> Charsets.UTF_16LE
            else -> Charsets.UTF_8
        }
        return String(bytes, charset as Charset).removePrefix("﻿")
    }

    private fun analyze(path: String, runtime: Map<String, String?> = emptyMap(), sql: String = "", cached: Boolean = true) =
        Findings.analyze(FindingsInput(plan(path), "CachedPlan", runtime, sql, cached))

    @Test
    fun `compiled value against runtime value in an actual plan, with root estimate and actual`() {
        val finding = analyze("efinspectortest/sniffed-actual.sqlplan").single { it.kind == FindingKind.COMPILED_VS_RUNTIME }
        val evidence = finding.evidence.toMap()
        assertEquals("@category", evidence["Parameter"])
        assertEquals("N'rare'", evidence["Compiled for"])
        assertTrue(evidence["Runtime value"]!!.startsWith("N'common'"))
        assertTrue(evidence.containsKey("Root estimated rows"))
        assertTrue(evidence.containsKey("Root actual rows"))
    }

    @Test
    fun `compiled value against the latest captured value in an estimated plan`() {
        val findings = analyze("efinspectortest/missing-index.sqlplan", runtime = mapOf("@__name_0" to "x")).filter { it.kind == FindingKind.COMPILED_VS_RUNTIME }
        assertTrue(findings.isEmpty(), "The plan has no parameter with that name")
        val clean = analyze("efinspectortest/clean-seek.sqlplan")
        assertTrue(clean.none { it.kind == FindingKind.COMPILED_VS_RUNTIME }, "No runtime value known: no finding")
    }

    @Test
    fun `same compiled and captured value is not a finding`() {
        val xml = plan("efinspectortest/sniffed-actual.sqlplan").replace("ParameterRuntimeValue=\"N&apos;common&apos;\"", "")
        val same = Findings.analyze(FindingsInput(xml, "CachedPlan", mapOf("@category" to "rare")))
        assertTrue(same.none { it.kind == FindingKind.COMPILED_VS_RUNTIME })
        val different = Findings.analyze(FindingsInput(xml, "CachedPlan", mapOf("@category" to "common")))
        val finding = different.single { it.kind == FindingKind.COMPILED_VS_RUNTIME }
        assertTrue(finding.evidence.toMap()["Runtime value"]!!.contains("latest captured"))
    }

    @Test
    fun `estimated rows off by ten times or more`() {
        val findings = analyze("efinspectortest/sniffed-actual.sqlplan").filter { it.kind == FindingKind.ROW_ESTIMATE }
        assertTrue(findings.isNotEmpty())
        val evidence = findings.first().evidence.toMap()
        val estimated = evidence["Estimated rows (all executions)"]!!.toDouble()
        val actual = evidence["Actual rows"]!!.toDouble()
        assertTrue(maxOf(estimated, actual) / maxOf(minOf(estimated, actual), 1.0) >= 10)
    }

    @Test
    fun `spills to tempdb`() {
        for (file in listOf("html-query-plan/HashSpillDetails.sqlplan", "html-query-plan/spilltotempdb.sqlplan")) {
            val spills = analyze(file).filter { it.title == "Spill to tempdb" }
            assertTrue(spills.isNotEmpty(), file)
            assertTrue(spills.any { it.evidence.toMap().containsKey("SpillLevel") || it.evidence.toMap()["Warning"]!!.contains("Spill") }, file)
        }
    }

    @Test
    fun `no join predicate`() {
        val finding = analyze("html-query-plan/issue_39.sqlplan").first { it.title == "No join predicate" }
        assertEquals("NoJoinPredicate", finding.evidence.toMap()["Warning"])
    }

    @Test
    fun `columns with no statistics name the columns`() {
        val finding = analyze("html-query-plan/columns_with_no_statistics.sqlplan").first { it.title == "Columns without statistics" }
        assertTrue(finding.evidence.toMap()["Columns"]!!.isNotBlank())
    }

    @Test
    fun `plan affecting convert`() {
        val finding = analyze("html-query-plan/issue7.sqlplan").first { it.title == "Conversion affects the plan" }
        val evidence = finding.evidence.toMap()
        assertTrue(evidence.containsKey("ConvertIssue"))
        assertTrue(evidence.containsKey("Expression"))
    }

    @Test
    fun `missing index is a suggestion with its columns`() {
        val findings = analyze("efinspectortest/missing-index.sqlplan").filter { it.kind == FindingKind.MISSING_INDEX }
        val finding = findings.single()
        val evidence = finding.evidence.toMap()
        assertTrue(evidence["Table"]!!.endsWith("[Items]"))
        assertEquals("[Name]", evidence["Equality columns"])
        assertTrue(finding.detail.contains("not a recommendation"))
        assertTrue(analyze("html-query-plan/index_update.sqlplan").any { it.kind == FindingKind.MISSING_INDEX })
    }

    @Test
    fun `memory grant well above use`() {
        val finding = analyze("html-query-plan/KeyLookup.sqlplan").single { it.kind == FindingKind.MEMORY_GRANT }
        assertEquals("1024", finding.evidence.toMap()["Granted KB"])
        assertEquals("72", finding.evidence.toMap()["Max used KB"])
        assertTrue(analyze("html-query-plan/adaptive_join.sqlplan").any { it.kind == FindingKind.MEMORY_GRANT })
        // A grant that was mostly used is fine.
        assertTrue(analyze("html-query-plan/HashSpillDetails.sqlplan").none { it.kind == FindingKind.MEMORY_GRANT })
    }

    @Test
    fun `optimizer timeout`() {
        val finding = analyze("html-query-plan/issue1-timeout.sqlplan").single { it.kind == FindingKind.OPTIMIZER_TIMEOUT }
        assertEquals("TimeOut", finding.evidence.toMap()["StatementOptmEarlyAbortReason"])
        assertTrue(analyze("html-query-plan/issue7.sqlplan").none { it.kind == FindingKind.OPTIMIZER_TIMEOUT })
    }

    @Test
    fun `recompile and missing cache row explain absent stats`() {
        val recompile = analyze("efinspectortest/clean-seek.sqlplan", sql = "SELECT 1 FROM t WHERE x = @p OPTION (RECOMPILE)")
        assertTrue(recompile.single { it.kind == FindingKind.NO_CACHE_STATS }.title.contains("RECOMPILE"))
        val evicted = analyze("efinspectortest/clean-seek.sqlplan", cached = false)
        assertEquals("No plan cache row", evicted.single { it.kind == FindingKind.NO_CACHE_STATS }.title)
        assertTrue(analyze("efinspectortest/clean-seek.sqlplan").none { it.kind == FindingKind.NO_CACHE_STATS })
    }

    @Test
    fun `a clean plan has no findings`() {
        assertEquals(emptyList<Any>(), analyze("efinspectortest/clean-seek.sqlplan"))
    }

    @Test
    fun `every finding states its evidence`() {
        val files = listOf(
            "efinspectortest/sniffed-actual.sqlplan", "efinspectortest/missing-index.sqlplan", "html-query-plan/HashSpillDetails.sqlplan",
            "html-query-plan/issue_39.sqlplan", "html-query-plan/issue7.sqlplan", "html-query-plan/KeyLookup.sqlplan",
            "html-query-plan/issue1-timeout.sqlplan", "html-query-plan/columns_with_no_statistics.sqlplan",
        )
        for (file in files) {
            for (finding in analyze(file)) {
                assertTrue(finding.evidence.isNotEmpty(), "${finding.title} in $file")
                assertTrue(finding.detail.isNotBlank())
            }
        }
    }

    @Test
    fun `parser refuses a dtd`() {
        val evil = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><ShowPlanXML xmlns="${ShowplanXml.NS}">&e;</ShowPlanXML>"""
        assertThrows<SAXParseException> { ShowplanXml.parse(evil) }
        assertThrows<SAXParseException> { Findings.analyze(FindingsInput(evil, "CachedPlan")) }
    }

    @Test
    fun `literal normalizing compares showplan and captured values`() {
        assertEquals("it's", Findings.normalize("N'it''s'"))
        assertEquals("42", Findings.normalize("((42))"))
        assertEquals("N'it''s'", Findings.literalOf("it's", "N'x'"))
        assertEquals("(42)", Findings.literalOf("42", "(5)"))
    }
}

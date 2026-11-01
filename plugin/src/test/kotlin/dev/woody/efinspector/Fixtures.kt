package dev.woody.efinspector

import java.nio.file.Files
import java.nio.file.Path

object Fixtures {
    val repoRoot: Path = Path.of(System.getProperty("efpi.repoRoot") ?: error("efpi.repoRoot is not set"))
    val protocolDir: Path = repoRoot.resolve("docs/protocol-fixtures")

    fun protocolLines(name: String): List<String> =
        Files.readAllLines(protocolDir.resolve(name)).filter { it.isNotBlank() }
}

package dev.woody.efinspector.server

import java.io.File
import java.nio.charset.StandardCharsets
import java.security.SecureRandom

object SocketPaths {
    /** sockaddr_un.sun_path is 104 bytes on macOS and 108 on Linux, including the terminating zero. */
    const val MAX_PATH_BYTES = 103

    private val random = SecureRandom()

    /**
     * A short path in the system temp folder. The IDE system folder is too deep on macOS for a socket path,
     * and java.io.tmpdir there is a long per-user folder, so Unix uses /tmp directly.
     */
    fun newSocketPath(windows: Boolean = isWindows(), windowsTemp: String? = System.getenv("TEMP")): String {
        val name = "efpi-${randomHex(4)}.sock"
        return if (windows) File(windowsTemp ?: System.getProperty("java.io.tmpdir"), name).path else "/tmp/$name"
    }

    fun fitsLimit(path: String): Boolean = path.toByteArray(StandardCharsets.UTF_8).size <= MAX_PATH_BYTES

    fun newToken(): String = randomHex(32)

    private fun randomHex(bytes: Int): String {
        val buffer = ByteArray(bytes)
        random.nextBytes(buffer)
        return buffer.joinToString("") { "%02x".format(it) }
    }

    private fun isWindows() = System.getProperty("os.name").startsWith("Windows", ignoreCase = true)
}

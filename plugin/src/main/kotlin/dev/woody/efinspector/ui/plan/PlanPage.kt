package dev.woody.efinspector.ui.plan

import java.util.Base64

/**
 * Builds the self-contained page that renders plans with the vendored html-query-plan, and the script that
 * passes a plan to it. Plan XML only ever reaches the page as a JSON string literal argument, never as
 * HTML or script text, so nothing in a plan can close a tag or run code.
 */
object PlanPage {
    private fun resource(name: String): ByteArray =
        PlanPage::class.java.getResourceAsStream("/html-query-plan/$name")?.use { it.readBytes() }
            ?: error("Missing html-query-plan resource $name")

    val html: String by lazy {
        val icons = Base64.getEncoder().encodeToString(resource("qp_icons.png"))
        val css = String(resource("qp.css"), Charsets.UTF_8).replace("url('qp_icons.png')", "url('data:image/png;base64,$icons')")
        val js = String(resource("qp.min.js"), Charsets.UTF_8)
        """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
        <style>$css</style>
        <style>
          html, body { margin: 0; padding: 8px; font-family: -apple-system, "Segoe UI", sans-serif; font-size: 12px; }
          body.dark { background: var(--bg); color: var(--fg); }
          body.dark div.qp-node { background-color: var(--node); border-color: var(--border); color: var(--fg); }
          body.dark div.qp-tt { background-color: var(--node); border-color: var(--border); color: var(--fg); }
          body.dark div.qp-tt table td, body.dark div.qp-tt table th { border-color: var(--border); }
          body.dark div.qp-statement-header { color: var(--fg); }
          body.dark svg line, body.dark svg polyline, body.dark svg path { stroke: var(--line); }
        </style>
        </head><body><div id="plan"></div>
        <script>$js</script>
        <script>
          window.efpiRender = function (xml, theme) {
            var body = document.body;
            body.className = theme.dark ? 'dark' : '';
            for (var key in theme.colors) body.style.setProperty('--' + key, theme.colors[key]);
            var container = document.getElementById('plan');
            container.innerHTML = '';
            try { QP.showPlan(container, xml, { jsTooltips: true }); }
            catch (e) { container.textContent = 'The plan could not be drawn: ' + e; }
          };
        </script>
        </body></html>
        """.trimIndent()
    }

    /** The call that renders [xml]. */
    fun renderScript(xml: String, dark: Boolean, colors: Map<String, String>): String {
        val theme = buildString {
            append("{\"dark\":").append(dark).append(",\"colors\":{")
            colors.entries.joinTo(this, ",") { (k, v) -> jsonString(k) + ":" + jsonString(v) }
            append("}}")
        }
        return "window.efpiRender(" + jsonString(xml) + "," + theme + ");"
    }

    /**
     * A JSON string literal that is also safe inside script text: quotes, backslashes and control characters are
     * escaped, and so are '<', '>', '&', U+2028 and U+2029, so "</script>" or a line separator can't end anything.
     */
    fun jsonString(value: String): String {
        val out = StringBuilder(value.length + 16).append('"')
        for (c in value) {
            when (c) {
                '"' -> out.append("\\\"")
                '\\' -> out.append("\\\\")
                '\n' -> out.append("\\n")
                '\r' -> out.append("\\r")
                '\t' -> out.append("\\t")
                '<', '>', '&', ' ', ' ' -> out.append("\\u").append(String.format("%04x", c.code))
                else -> if (c.code < 0x20) out.append("\\u").append(String.format("%04x", c.code)) else out.append(c)
            }
        }
        return out.append('"').toString()
    }
}

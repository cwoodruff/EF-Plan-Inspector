package dev.woody.efinspector.ui

import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBLoadingPanel
import com.intellij.openapi.Disposable
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import java.awt.BorderLayout
import java.awt.CardLayout
import javax.swing.JComponent
import javax.swing.JPanel
import javax.swing.SwingConstants

/**
 * Switches between a tab's content and its empty, loading, error and unsupported states,
 * so no tab ever shows a blank panel.
 */
class StatePanel(content: JComponent, parent: Disposable) : JPanel(CardLayout()) {
    private val message = JBLabel("", SwingConstants.CENTER).apply {
        border = JBUI.Borders.empty(12)
        foreground = UIUtil.getContextHelpForeground()
    }
    private val loading = JBLoadingPanel(BorderLayout(), parent)

    init {
        add(content, CONTENT)
        add(JPanel(BorderLayout()).apply { add(message, BorderLayout.CENTER) }, MESSAGE)
        add(loading, LOADING)
        showMessage("Select a statement.")
    }

    fun showContent() {
        loading.stopLoading()
        (layout as CardLayout).show(this, CONTENT)
    }

    fun showEmpty(text: String) = showMessage(text)

    fun showUnsupported(text: String) = showMessage(text)

    fun showError(text: String) = showMessage("<html><div style='text-align:center'>${escape(text)}</div></html>")

    fun showLoading(text: String) {
        loading.setLoadingText(text)
        loading.startLoading()
        (layout as CardLayout).show(this, LOADING)
    }

    private fun showMessage(text: String) {
        loading.stopLoading()
        message.text = if (text.startsWith("<html>")) text else "<html><div style='text-align:center'>${escape(text)}</div></html>"
        (layout as CardLayout).show(this, MESSAGE)
    }

    private fun escape(text: String) = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\n", "<br>")

    private companion object {
        const val CONTENT = "content"
        const val MESSAGE = "message"
        const val LOADING = "loading"
    }
}

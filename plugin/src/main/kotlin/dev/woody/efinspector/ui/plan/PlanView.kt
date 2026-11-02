package dev.woody.efinspector.ui.plan

import com.intellij.ide.ui.LafManagerListener
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.editor.colors.EditorColorsManager
import com.intellij.openapi.util.Disposer
import com.intellij.ui.JBColor
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.components.JBTextArea
import com.intellij.ui.jcef.JBCefApp
import com.intellij.ui.jcef.JBCefBrowser
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import org.cef.browser.CefBrowser
import org.cef.browser.CefFrame
import org.cef.handler.CefLifeSpanHandlerAdapter
import org.cef.handler.CefLoadHandlerAdapter
import org.cef.handler.CefRequestHandlerAdapter
import org.cef.network.CefRequest
import java.awt.BorderLayout
import java.awt.Color
import javax.swing.JPanel

/**
 * Draws a showplan with html-query-plan in JCEF. Without JCEF, shows the XML as text.
 * The page can't navigate anywhere or open windows, and it follows the IDE's light or dark theme.
 */
class PlanView(parent: Disposable) : JPanel(BorderLayout()), Disposable {
    private val browser: JBCefBrowser? = if (JBCefApp.isSupported()) JBCefBrowser() else null
    private val text = JBTextArea().apply {
        isEditable = false
        font = JBUI.Fonts.create(java.awt.Font.MONOSPACED, 12)
    }
    private var loaded = false
    private var pendingXml: String? = null
    private var pageUrl: String? = null

    val usesBrowser: Boolean get() = browser != null

    init {
        Disposer.register(parent, this)
        if (browser != null) {
            Disposer.register(this, browser)
            val client = browser.jbCefClient
            client.addLoadHandler(object : CefLoadHandlerAdapter() {
                override fun onLoadEnd(cefBrowser: CefBrowser, frame: CefFrame, httpStatusCode: Int) {
                    if (!frame.isMain) return
                    ApplicationManager.getApplication().invokeLater {
                        loaded = true
                        pendingXml?.let(::render)
                    }
                }
            }, browser.cefBrowser)
            client.addRequestHandler(object : CefRequestHandlerAdapter() {
                override fun onBeforeBrowse(cefBrowser: CefBrowser, frame: CefFrame, request: CefRequest, userGesture: Boolean, isRedirect: Boolean): Boolean {
                    // Only the page itself may load. Links in a plan or tooltip never navigate.
                    val allowed = pageUrl == null || request.url == pageUrl
                    if (pageUrl == null) pageUrl = request.url
                    return !allowed
                }
            }, browser.cefBrowser)
            client.addLifeSpanHandler(object : CefLifeSpanHandlerAdapter() {
                override fun onBeforePopup(cefBrowser: CefBrowser, frame: CefFrame, targetUrl: String?, targetFrameName: String?): Boolean = true
            }, browser.cefBrowser)
            browser.loadHTML(PlanPage.html)
            add(browser.component, BorderLayout.CENTER)
            ApplicationManager.getApplication().messageBus.connect(this)
                .subscribe(LafManagerListener.TOPIC, LafManagerListener { pendingXml?.let(::render) })
        } else {
            add(JBScrollPane(text), BorderLayout.CENTER)
        }
    }

    fun show(xml: String) {
        pendingXml = xml
        if (browser == null) {
            text.text = xml
            text.caretPosition = 0
        } else if (loaded) {
            render(xml)
        }
    }

    private fun render(xml: String) {
        val dark = !JBColor.isBright()
        val scheme = EditorColorsManager.getInstance().globalScheme
        val colors = mapOf(
            "bg" to css(scheme.defaultBackground),
            "fg" to css(scheme.defaultForeground),
            "node" to css(UIUtil.getPanelBackground()),
            "border" to css(JBColor.border()),
            "line" to css(UIUtil.getContextHelpForeground()),
        )
        browser?.cefBrowser?.executeJavaScript(PlanPage.renderScript(xml, dark, colors), "", 0)
    }

    private fun css(color: Color) = String.format("#%02x%02x%02x", color.red, color.green, color.blue)

    override fun dispose() {
        pendingXml = null
    }
}

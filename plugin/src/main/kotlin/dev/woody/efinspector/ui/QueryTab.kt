package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.openapi.editor.EditorFactory
import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.fileTypes.FileTypeManager
import com.intellij.openapi.fileTypes.PlainTextFileType
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.ui.JBSplitter
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.ui.ColoredListCellRenderer
import com.intellij.ui.DoubleClickListener
import com.intellij.ui.EditorTextField
import com.intellij.ui.SimpleTextAttributes
import com.intellij.ui.components.JBLabel
import com.intellij.ui.components.JBList
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.table.JBTable
import com.intellij.util.ui.FormBuilder
import com.intellij.util.ui.JBUI
import dev.woody.efinspector.model.Execution
import dev.woody.efinspector.protocol.CommandParameter
import dev.woody.efinspector.protocol.SourceFrame
import java.awt.BorderLayout
import java.awt.event.KeyAdapter
import java.awt.event.KeyEvent
import java.awt.event.MouseEvent
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import javax.swing.DefaultListModel
import javax.swing.JList
import javax.swing.JPanel
import javax.swing.table.DefaultTableModel

/** SQL, parameters, timings, row count and C# frames of one execution, with click-through to source. */
class QueryTab(private val project: Project, parent: Disposable) : DetailTab {
    override val title = "Query"

    private val sqlFileType = FileTypeManager.getInstance().getFileTypeByExtension("sql").takeUnless { it.isBinary }
        ?: PlainTextFileType.INSTANCE
    private val sqlView = EditorTextField(EditorFactory.getInstance().createDocument(""), project, sqlFileType, true, false).apply {
        setFontInheritedFromLAF(false)
        addSettingsProvider { it.settings.isLineNumbersShown = true; it.settings.isUseSoftWraps = true }
    }
    private val executions = ComboBox<ExecutionItem>()
    private val details = JBLabel()
    private val parameters = object : DefaultTableModel(arrayOf("Name", "Type", "Size", "Direction", "Value"), 0) {
        override fun isCellEditable(row: Int, column: Int) = false
    }
    private val frames = DefaultListModel<SourceFrame>()
    private val frameList = JBList(frames)
    private val content = JPanel(BorderLayout())
    private val state = StatePanel(content, parent)
    private var shownSqlHash: String? = null
    private var updating = false
    private var current: List<Execution> = emptyList()

    override val component = state

    private data class ExecutionItem(val index: Int, val label: String) {
        override fun toString() = label
    }

    init {
        val top = JPanel(BorderLayout()).apply {
            border = JBUI.Borders.empty(4)
            add(JBLabel("Execution: "), BorderLayout.WEST)
            add(executions, BorderLayout.CENTER)
        }
        executions.addActionListener { if (!updating) showExecution() }

        frameList.cellRenderer = object : ColoredListCellRenderer<SourceFrame>() {
            override fun customizeCellRenderer(list: JList<out SourceFrame>, value: SourceFrame, index: Int, selected: Boolean, hasFocus: Boolean) {
                append(value.method)
                append("  ${Format.fileName(value.file)}:${value.line}", SimpleTextAttributes.LINK_ATTRIBUTES)
                if (value.approximate) append("  approximate line", SimpleTextAttributes.GRAYED_ATTRIBUTES)
            }
        }
        object : DoubleClickListener() {
            override fun onDoubleClick(event: MouseEvent): Boolean {
                frameList.selectedValue?.let(::navigate)
                return true
            }
        }.installOn(frameList)
        frameList.addKeyListener(object : KeyAdapter() {
            override fun keyPressed(e: KeyEvent) {
                if (e.keyCode == KeyEvent.VK_ENTER) frameList.selectedValue?.let(::navigate)
            }
        })

        val lower = FormBuilder.createFormBuilder()
            .addComponent(details)
            .addLabeledComponentFillVertically("Parameters", JBScrollPane(JBTable(parameters)))
            .addLabeledComponentFillVertically("C# call stack (double-click to open)", JBScrollPane(frameList))
            .panel.apply { border = JBUI.Borders.empty(4) }

        val splitter = JBSplitter(true, 0.4f).apply {
            firstComponent = sqlView
            secondComponent = lower
        }
        content.add(top, BorderLayout.NORTH)
        content.add(splitter, BorderLayout.CENTER)
    }

    override fun show(selection: Selection?) {
        if (selection == null) {
            shownSqlHash = null
            state.showEmpty("Select a statement.")
            return
        }
        val group = selection.group
        current = group.executions.toList()
        if (current.isEmpty()) {
            state.showEmpty("No executions kept for this statement.")
            return
        }
        val formatter = DateTimeFormatter.ofPattern("HH:mm:ss.SSS").withZone(ZoneId.systemDefault())
        val keepIndex = if (shownSqlHash == group.sqlHash) executions.selectedIndex else -1
        updating = true
        executions.removeAllItems()
        current.withIndex().reversed().forEach { (i, e) ->
            val label = "${formatter.format(e.startedAt)}  ${Format.ms(e.command.durationMs)}" + if (e.command.error != null) "  failed" else ""
            executions.addItem(ExecutionItem(i, label))
        }
        executions.selectedIndex = if (keepIndex in 0 until executions.itemCount && shownSqlHash == group.sqlHash) keepIndex else 0
        updating = false
        if (shownSqlHash != group.sqlHash) sqlView.text = group.sql
        shownSqlHash = group.sqlHash
        showExecution()
        state.showContent()
    }

    private fun showExecution() {
        val item = executions.selectedItem as? ExecutionItem ?: return
        val execution = current.getOrNull(item.index) ?: return
        val c = execution.command
        val rows = execution.rows?.toString() ?: if (c.executeMethod == "ExecuteReader") "not reported yet" else "n/a"
        val lines = buildList {
            add("Duration" to Format.ms(c.durationMs))
            add("Rows read" to rows)
            c.recordsAffected?.let { add("Records affected" to it.toString()) }
            add("Method" to c.executeMethod + if (c.isAsync) " (async)" else "")
            add("EF source" to c.source)
            add("Server" to listOfNotNull(c.dataSource, c.database).joinToString(" / "))
            add("Call site from" to c.callSiteSource)
            c.error?.let { add("Error" to "${it.type}${it.number?.let { n -> " $n" } ?: ""}: ${it.message}") }
        }
        details.text = "<html><table>" + lines.joinToString("") { (k, v) -> "<tr><td><b>${esc(k)}</b></td><td>${esc(v)}</td></tr>" } + "</table></html>"

        parameters.rowCount = 0
        c.parameters.forEach { p -> parameters.addRow(arrayOf(p.name, typeOf(p), sizeOf(p), p.direction, valueOf(p))) }

        frames.clear()
        c.frames.forEach(frames::addElement)
        if (c.frames.isEmpty()) frameList.emptyText.text = "No user code on the stack for this command."
    }

    private fun typeOf(p: CommandParameter) = p.providerType ?: p.dbType

    private fun sizeOf(p: CommandParameter) = when {
        p.precision > 0 || p.scale > 0 -> "(${p.precision}, ${p.scale})"
        p.size != 0 -> if (p.size < 0) "max" else p.size.toString()
        else -> ""
    }

    private fun valueOf(p: CommandParameter) = when {
        p.masked -> "(hidden)"
        p.isNull -> "NULL"
        else -> p.value ?: "NULL"
    }

    private fun navigate(frame: SourceFrame) {
        val file = LocalFileSystem.getInstance().findFileByPath(frame.file) ?: return
        OpenFileDescriptor(project, file, maxOf(frame.line - 1, 0), maxOf(frame.column - 1, 0)).navigate(true)
    }

    private fun esc(text: String) = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
}

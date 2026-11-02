package dev.woody.efinspector.ui.plan

import com.intellij.openapi.fileChooser.FileChooserFactory
import com.intellij.openapi.fileChooser.FileSaverDescriptor
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileTypes.FileTypeManager
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.Messages
import com.intellij.testFramework.LightVirtualFile
import dev.woody.efinspector.protocol.PlanEntry
import java.nio.charset.StandardCharsets
import java.nio.file.Files

object PlanActions {
    /** Opens the XML in an in-memory editor tab. Nothing is written to disk. */
    fun openXml(project: Project, plan: PlanEntry) {
        val type = FileTypeManager.getInstance().getFileTypeByExtension("xml")
        val file = LightVirtualFile("${plan.label}.sqlplan.xml", type, plan.xml)
        file.isWritable = false
        FileEditorManager.getInstance(project).openFile(file, true)
    }

    /** Saves a .sqlplan after warning that plans can contain parameter values. */
    fun save(project: Project, plan: PlanEntry) {
        val answer = Messages.showOkCancelDialog(
            project,
            "Query plans can contain parameter values: the values a plan was compiled for, runtime values in actual " +
                "plans, and constants in the SQL text. The file will hold them in plain text.\n\nSave the plan anyway?",
            "Save Plan",
            "Save",
            Messages.getCancelButton(),
            Messages.getWarningIcon(),
        )
        if (answer != Messages.OK) return
        val descriptor = FileSaverDescriptor("Save Plan", "Saves the plan as a .sqlplan file.", "sqlplan")
        val target = FileChooserFactory.getInstance().createSaveFileDialog(descriptor, project).save("plan.sqlplan") ?: return
        Files.writeString(target.file.toPath(), plan.xml, StandardCharsets.UTF_8)
    }
}

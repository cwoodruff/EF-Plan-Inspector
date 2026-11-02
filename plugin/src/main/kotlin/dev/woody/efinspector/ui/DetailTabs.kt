package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.openapi.project.Project
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.plan.CompareTab
import dev.woody.efinspector.ui.plan.FindingsTab
import dev.woody.efinspector.ui.plan.HistoryTab
import dev.woody.efinspector.ui.plan.PlanTab
import dev.woody.efinspector.ui.plan.StatsTab
import dev.woody.efinspector.ui.plan.TablesTab

object DetailTabs {
    fun create(project: Project, parent: Disposable): List<DetailTab> {
        val service = InspectorService.getInstance(project)
        return listOf(
            QueryTab(project, parent),
            PlanTab(project, service, parent),
            CompareTab(service, parent),
            FindingsTab(service, parent),
            StatsTab(project, service, parent),
            HistoryTab(service, parent),
            TablesTab(service, parent),
        )
    }
}

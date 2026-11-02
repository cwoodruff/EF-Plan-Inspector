package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.openapi.project.Project
import dev.woody.efinspector.server.InspectorService
import dev.woody.efinspector.ui.plan.PlanTab
import dev.woody.efinspector.ui.plan.StatsTab

object DetailTabs {
    fun create(project: Project, parent: Disposable): List<DetailTab> {
        val service = InspectorService.getInstance(project)
        return listOf(
            QueryTab(project, parent),
            PlanTab(project, service, parent),
            StatsTab(project, service, parent),
        )
    }
}

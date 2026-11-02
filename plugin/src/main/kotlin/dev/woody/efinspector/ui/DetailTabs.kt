package dev.woody.efinspector.ui

import com.intellij.openapi.Disposable
import com.intellij.openapi.project.Project

object DetailTabs {
    fun create(project: Project, parent: Disposable): List<DetailTab> = listOf(
        QueryTab(project, parent),
    )
}

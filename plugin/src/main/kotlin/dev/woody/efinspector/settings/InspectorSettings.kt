package dev.woody.efinspector.settings

import com.intellij.openapi.components.BaseState
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.SimplePersistentStateComponent
import com.intellij.openapi.components.State
import com.intellij.openapi.components.Storage
import com.intellij.openapi.components.service
import com.intellij.openapi.project.Project

class InspectorProjectState : BaseState() {
    var enabled by property(true)
}

/** Per-solution switch, shown as a toggle in the tool window. */
@Service(Service.Level.PROJECT)
@State(name = "EfPlanInspectorProject", storages = [Storage("efPlanInspector.xml")])
class InspectorProjectSettings : SimplePersistentStateComponent<InspectorProjectState>(InspectorProjectState()) {
    var enabled: Boolean
        get() = state.enabled
        set(value) {
            state.enabled = value
        }

    companion object {
        fun getInstance(project: Project): InspectorProjectSettings = project.service()
    }
}

class InspectorAppState : BaseState() {
    var revealParameters by property(false)
    var allowedHosts by string("")
    var nPlusOneThreshold by property(10)
    var nPlusOneWindowMs by property(1000)
    var maxGroupsPerRun by property(500)
}

/** Settings shared by all solutions. */
@Service(Service.Level.APP)
@State(name = "EfPlanInspector", storages = [Storage("efPlanInspector.xml")])
class InspectorAppSettings : SimplePersistentStateComponent<InspectorAppState>(InspectorAppState()) {
    fun limits() = dev.woody.efinspector.model.CaptureLimits(
        maxGroupsPerRun = state.maxGroupsPerRun.coerceAtLeast(10),
        nPlusOneThreshold = state.nPlusOneThreshold.coerceAtLeast(2),
        nPlusOneWindowMs = state.nPlusOneWindowMs.toLong().coerceAtLeast(1),
    )

    val allowedHostList: List<String>
        get() = state.allowedHosts.orEmpty().split(',', ';').map { it.trim() }.filter { it.isNotEmpty() }

    companion object {
        fun getInstance(): InspectorAppSettings = com.intellij.openapi.application.ApplicationManager.getApplication().service()
    }
}

package dev.woody.efinspector.settings

import com.intellij.openapi.options.BoundConfigurable
import com.intellij.openapi.ui.DialogPanel
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.bindIntText
import com.intellij.ui.dsl.builder.bindSelected
import com.intellij.ui.dsl.builder.bindText
import com.intellij.ui.dsl.builder.columns
import com.intellij.ui.dsl.builder.panel

/** Settings > Tools > EF Plan Inspector. */
class InspectorConfigurable : BoundConfigurable("EF Plan Inspector") {
    private val state get() = InspectorAppSettings.getInstance().state

    override fun createPanel(): DialogPanel = panel {
        group("Privacy") {
            row {
                checkBox("Reveal parameter values")
                    .bindSelected({ state.revealParameters }, { state.revealParameters = it })
                    .comment(
                        "Off: parameter names and types are shown, values are hidden, unless the app enables " +
                            "sensitive data logging. Applies to the next launch."
                    )
            }
        }
        group("Plans") {
            row("Allowed hosts:") {
                textField()
                    .align(AlignX.FILL)
                    .bindText({ state.allowedHosts.orEmpty() }, { state.allowedHosts = it })
                    .comment(
                        "Plan features only contact SQL Server on this machine. List other hosts, separated by commas, " +
                            "to allow them too. Capture works everywhere."
                    )
            }
        }
        group("Capture") {
            row("Possible N+1 when a statement runs") {
                intTextField(2..100_000).bindIntText({ state.nPlusOneThreshold }, { state.nPlusOneThreshold = it }).columns(6)
                label("times within")
                intTextField(1..600_000).bindIntText({ state.nPlusOneWindowMs }, { state.nPlusOneWindowMs = it }).columns(7)
                label("ms")
            }
            row("Maximum statements kept per run:") {
                intTextField(10..100_000).bindIntText({ state.maxGroupsPerRun }, { state.maxGroupsPerRun = it }).columns(7)
            }
            row {
                comment("Captured data stays in memory and is discarded when you clear it or close the solution.")
            }
        }
    }
}

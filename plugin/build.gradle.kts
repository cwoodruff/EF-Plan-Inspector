import org.gradle.api.tasks.testing.logging.TestExceptionFormat
import org.jetbrains.intellij.platform.gradle.tasks.PrepareSandboxTask
import org.jetbrains.intellij.platform.gradle.tasks.VerifyPluginTask

plugins {
    alias(libs.plugins.gradleIntelliJPlatform)
    alias(libs.plugins.gradleJvmWrapper)
    alias(libs.plugins.kotlinJvm)
    id("java")
}

group = "dev.woody.efinspector"
version = providers.gradleProperty("pluginVersion").get()

repositories {
    mavenCentral()
    intellijPlatform {
        defaultRepositories()
        jetbrainsRuntime()
    }
}

dependencies {
    intellijPlatform {
        rider(libs.versions.riderSdk) {
            useInstaller = false
        }
        jetbrainsRuntime()
        bundledModule("intellij.rider.rdclient.dotnet")
        bundledPlugin("com.intellij.modules.jcef")
        pluginVerifier()
    }

    testImplementation(libs.junit.jupiter)
    testRuntimeOnly(libs.junit.launcher)
    // The platform's test bootstrap loads JUnit 4 classes even when the tests use JUnit 5.
    testRuntimeOnly(libs.junit4)
}

kotlin {
    jvmToolchain(25)
    compilerOptions {
        // No DefaultImpls bridges: they would call deprecated platform defaults and fail the verifier.
        jvmDefault.set(org.jetbrains.kotlin.gradle.dsl.JvmDefaultMode.NO_COMPATIBILITY)
    }
}

val repoRoot = rootDir.parentFile
val agentProject = File(repoRoot, "agent/src/EfPlanInspector.Agent")
val agentOut = layout.buildDirectory.dir("agent")

// The startup hook ships inside the plugin, so every sandbox and distribution builds it first.
val buildAgent = tasks.register<Exec>("buildAgent") {
    inputs.dir(agentProject).withPropertyName("agentSources")
        .withPathSensitivity(PathSensitivity.RELATIVE)
    outputs.dir(agentOut)
    workingDir = repoRoot
    executable = "dotnet"
    args(
        "build", agentProject.path,
        "-c", "Release",
        "-o", agentOut.get().asFile.path,
        "-p:TreatWarningsAsErrors=true",
        "-nologo", "-v", "quiet",
    )
}

intellijPlatform {
    pluginConfiguration {
        ideaVersion {
            sinceBuild = providers.gradleProperty("pluginSinceBuild")
            untilBuild = provider { null }
        }
    }
    pluginVerification {
        ides {
            create(org.jetbrains.intellij.platform.gradle.IntelliJPlatformType.Rider, libs.versions.riderSdk) {
                useInstaller = false
            }
        }
        failureLevel = listOf(
            VerifyPluginTask.FailureLevel.COMPATIBILITY_PROBLEMS,
            VerifyPluginTask.FailureLevel.INVALID_PLUGIN,
            VerifyPluginTask.FailureLevel.DEPRECATED_API_USAGES,
            VerifyPluginTask.FailureLevel.SCHEDULED_FOR_REMOVAL_API_USAGES,
            VerifyPluginTask.FailureLevel.INTERNAL_API_USAGES,
            VerifyPluginTask.FailureLevel.NON_EXTENDABLE_API_USAGES,
            VerifyPluginTask.FailureLevel.OVERRIDE_ONLY_API_USAGES,
        )
    }
    buildSearchableOptions = false
}

tasks {
    withType<PrepareSandboxTask> {
        dependsOn(buildAgent)
        from(agentOut) {
            include("EfPlanInspector.Agent.dll", "EfPlanInspector.Agent.pdb")
            into("${rootProject.name}/agent")
        }
    }

    runIde {
        jvmArgs("-Xmx2048m")
    }

    test {
        useJUnitPlatform()
        systemProperty("efpi.repoRoot", repoRoot.path)
        testLogging {
            exceptionFormat = TestExceptionFormat.FULL
            events("failed", "skipped")
        }
    }
}

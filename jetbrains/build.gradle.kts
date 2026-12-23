import org.jetbrains.intellij.platform.gradle.TestFrameworkType
import org.jetbrains.kotlin.gradle.dsl.JvmDefaultMode
import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.jetbrains.kotlin.gradle.dsl.KotlinVersion

plugins {
    id("org.jetbrains.kotlin.jvm") version "2.2.21"
    id("org.jetbrains.intellij.platform") version "2.20.1"
}

group = "fr.camra"
version = "0.1.0"

// -PlocalIde=<folder of an IDE> builds and tests against it, without downloading anything from JetBrains.
val localIde = providers.gradleProperty("localIde").orNull

repositories {
    mavenCentral()
    intellijPlatform { if (localIde == null) defaultRepositories() else localPlatformArtifacts() }
}

dependencies {
    intellijPlatform {
        // the oldest supported version, so that nothing newer is used by mistake
        if (localIde == null) {
            intellijIdeaCommunity("2024.3.4.1")
            testFramework(TestFrameworkType.Platform)
        } else local(localIde)
    }
    if (localIde != null) testImplementation(files("$localIde/lib/testFramework.jar"))
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.opentest4j:opentest4j:1.3.0")   // used by the test framework, which does not declare it
}

kotlin {
    jvmToolchain(21)
    compilerOptions {
        jvmTarget = JvmTarget.JVM_21
        apiVersion = KotlinVersion.KOTLIN_2_0   // Kotlin library of the oldest supported IDE
        languageVersion = KotlinVersion.KOTLIN_2_0
        jvmDefault = JvmDefaultMode.NO_COMPATIBILITY   // else each class repeats the methods of its interfaces, internal ones too
    }
}

intellijPlatform {
    buildSearchableOptions = false
    instrumentCode = false   // only for forms and @NotNull of Java code: there is none
    pluginConfiguration {
        ideaVersion {
            sinceBuild = "243"
            untilBuild = provider { null }
        }
    }
    pluginVerification { ides { recommended() } }
}

tasks {
    // The page and the translations are those of the VS Code extension: one copy, in ../vscode.
    processResources {
        val version = mapOf("version" to project.version)
        inputs.properties(version)
        filesMatching("fr/camra/version.txt") { expand(version) }
        from("../vscode/media") { include("chat.js", "chat.css", "md.js", "icon.png"); into("page") }
        from("../vscode/l10n") { into("l10n") }
        from("../vscode") { include("package.nls*.json"); into("l10n") }
    }
    buildPlugin { archiveFileName = "camra-jetbrains.zip" }
}

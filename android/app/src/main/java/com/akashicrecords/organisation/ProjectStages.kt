package com.akashicrecords.organisation

import com.akashicrecords.data.ProjectTask

/**
 * A project cut into stages (« étapes »). A stage is a line of the project's own list (ProjectTask.IsStage); its tasks
 * point at it (StageId). A project without any stage stays the plain list it was. Same rules as the desktop's
 * Domain/ProjectStages.cs: change both together.
 */
internal data class ProjectStage(val head: ProjectTask, val tasks: List<ProjectTask>) {
    val done: Int get() = tasks.count { it.IsDone }
    /** « pas découpé »: named, but not cut into tasks yet. */
    val isUncut: Boolean get() = tasks.isEmpty()
    val isFinished: Boolean get() = tasks.isNotEmpty() && done == tasks.size
    val progress: String get() = if (isUncut) "pas découpé" else if (isFinished) "fini" else "$done sur ${tasks.size}"
}

internal object ProjectStages {
    private val ORDER = compareBy<ProjectTask>({ it.SortOrder }, { it.Id })

    fun tasks(lines: List<ProjectTask>) = lines.filter { !it.IsStage }

    /** The stages in their order, each with its tasks. A task without a stage (added before the project was cut, or by a
     * device that does not know the stages) belongs to the first one. */
    fun of(lines: List<ProjectTask>): List<ProjectStage> {
        val heads = lines.filter { it.IsStage }.sortedWith(ORDER)
        if (heads.isEmpty()) return emptyList()
        val known = heads.map { it.Id }.toSet()
        val byStage = tasks(lines).groupBy { t -> t.StageId?.takeIf { it in known } ?: heads[0].Id }
        return heads.map { ProjectStage(it, byStage[it.Id].orEmpty().sortedWith(ORDER)) }
    }

    /** Where the project stands: the first stage not finished; -1 when all are (or there is none). */
    fun current(stages: List<ProjectStage>): Int = stages.indexOfFirst { !it.isFinished }

    /** The next task of a project: the first one open, in the current stage when it has stages. */
    fun next(lines: List<ProjectTask>): ProjectTask? {
        val stages = of(lines)
        if (stages.isEmpty()) return lines.sortedWith(ORDER).firstOrNull { !it.IsDone }
        return stages.getOrNull(current(stages))?.tasks?.firstOrNull { !it.IsDone }
    }

    /** « étape 2 sur 4 », « toutes les étapes finies »; null without stages. */
    fun where(stages: List<ProjectStage>): String? {
        if (stages.isEmpty()) return null
        val current = current(stages)
        return if (current < 0) "toutes les étapes finies" else "étape ${current + 1} sur ${stages.size}"
    }
}

/** How far a project is, 0..1: cut into stages, each counts the same (one not cut yet as nothing done). */
internal fun projectShare(lines: List<ProjectTask>): Float {
    val stages = ProjectStages.of(lines)
    if (stages.isNotEmpty()) return stages.map { if (it.isUncut) 0f else it.done.toFloat() / it.tasks.size }.average().toFloat()
    return if (lines.isEmpty()) 0f else lines.count { it.IsDone }.toFloat() / lines.size
}

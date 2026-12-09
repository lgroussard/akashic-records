package com.akashicrecords.collections

import com.akashicrecords.sortedByFrench

/**
 * The order of the evaluation axes offered on a fiche: those already used by a work of the same category first, then the
 * others; each group in French order. Same rule on the PC (AkashicRecords.Domain/AxisOrder.cs), checked by both against
 * tests/collections-rules.tsv.
 */
object AxisOrder {
    fun <T> usedFirst(axes: List<T>, name: (T) -> String, used: (T) -> Boolean): List<T> {
        val (inUse, others) = axes.partition(used)
        return inUse.sortedByFrench(name) + others.sortedByFrench(name)
    }
}

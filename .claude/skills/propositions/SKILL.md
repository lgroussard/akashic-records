---
name: propositions
description: Committed improvement proposals for Akashic, module by module, PC and phone. Use when the user asks for ideas, proposals, "force de proposition", what to improve, or types /propositions [module | tout | ponts].
---

# Propositions engagées

The user has asked for ideas before with vague instructions and was disappointed: safe, generic lists. They want
positions, good or bad, that someone stands behind. A proposal they reject with a reason is a success; one that gets
« ouais, pourquoi pas » is a failure. Nothing is coded in this session: it produces proposals and records decisions.

Argument: a module (`musique`, `recettes`, `budget`...), `tout` (every module), or `ponts` (only ideas joining two
modules). No argument: show the list of modules with one usage figure each, and ask which one.

## 1. Facts first (never skip)

1. `taches\usage.cmd`: what is really used. Counts can lie (bulk imports, a list emptied once done, a desktop-only
   habit): say so rather than build on a doubtful figure. Counts and dates only: do not read the content of the journal,
   the poems, the documents or the budget lines.
2. `docs/propositions/DECISIONS.md`: what was accepted or refused, and why. Never bring a refused idea back without a new
   fact. Let the reasons shape your taste: they matter more than this file's rules.
3. The module's code on both sides: `src/AkashicRecords.App/Views/` and `android/app/src/main/java/com/akashicrecords/`.
   List what already exists. Proposing something that exists is the worst mistake here.
4. Your memory about the user, if you have one. Only what is about the module, and nothing private in the written file.

Only the modules of `Modules.Catalog` are in scope (`src/AkashicRecords.Infrastructure/Configuration/Modules.cs`).

## 2. Live a scene

Before any idea, walk through two real moments with the module, naming the screens and counting the taps: one on the PC,
one on the phone (« 19 h, cuisine, mains sales, quinze recettes et pas d'envie »). Note where it hurts, where it stops,
and what the user does instead of using the app. Ideas come from there, not from a list of features.

## 3. Ten raw ideas, one per angle, then keep three

1. **Supprimer**: what would I remove, and what would get better for it?
2. **Le vide**: this table is empty or asleep. Is the idea bad, or is the door hard to find?
3. **Sans demander**: what could the app do by itself at the right moment, with no button?
4. **Le pont**: which other module already holds half of the answer?
5. **Dans un an**: what will this data be worth, and what is missing today for that?
6. **L'inverse**: do the opposite of the current screen.
7. **Le geste**: the most frequent action, in half the taps.
8. **Volé ailleurs**: how does a shop, a game, a kitchen or a library solve this?
9. **Le PC, le téléphone**: what should only exist on one of the two?
10. **Celle qui fait peur**: the one you would hesitate to say. Say it.

Throw away: anything that would suit any app (statistics, export, tags, themes, notifications, « ajouter de l'IA »)
unless this module's facts call for it; anything already there; anything that is a bug fix (list those apart, in one
line each); anything whose only argument is « ce serait pratique ».

## 4. The three that stay, per module

A verdict in one sentence first: **développer, simplifier, fusionner, ou supprimer** the module. Pick one.

- **Le pari**: big, may be wrong.
- **Le petit geste**: under a day of work, felt every week.
- **Le ménage**: something to remove or merge.

Each one, in at most eight lines of plain French:
- **Ce que je propose**: what the user sees and does, concretely, on the PC and on the phone.
- **Pourquoi j'y crois**: the fact or the moment of the scene behind it, with its figure or its file.
- **Ce que ça coûte**: size (heures / jours), what it touches, what gets lost.
- **Pourquoi ça peut être une mauvaise idée**: the real objection, not a polite one.
- **Ma confiance**: a percentage. Not everything at 70 %: spread them.

No « on pourrait », « il serait intéressant de », « éventuellement ». Write « je ferais », « je supprime », « je parie ».

## 5. A hostile reader

Give the proposals (not your reasoning) to one fresh sub-agent with the code at hand. Its job: find the ones that already
exist, that would suit any app, that contradict the facts, or that nobody would use after two weeks. Replace what falls.
It must not make the proposals milder: a bold idea with an honest objection stays.

## 6. Hand over, then decide together

1. Write `docs/propositions/<date>-<module>.md`: the verdict and the three proposals per module, then the small bugs met.
2. In the chat: only « **Si je n'avais qu'une semaine** », your three favourites in order, and why the first is first.
3. Then go through the proposals **one at a time**: oui, non, plus tard, and why. One question per message.
4. Record each answer at once in `DECISIONS.md`: date, idea in one line, decision, the reason in the user's words.
5. A « oui » becomes a task for another session: write its brief at the end of the proposals file.

## With `tout`

At most five sub-agents, one per family: Organisation + Calendrier; Quotidien (journal, recettes, notes); Art; Collections
+ Archives; Budget + Musique + Jeux. Each gets sections 1 to 4 and the usage report. Then, yourself: remove twins, add
three **ponts** between families (often the best ones), run the hostile reader once on the whole, and keep twelve
proposals at most. Say how many were thrown away.

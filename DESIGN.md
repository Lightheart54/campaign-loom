# GM Studio: design draft

Status: steps 1 to 3 (interview, threads, concept), the debrief (6) and threads that can be worked on at any time (story threads, player characters and NPCs) are built. So are links between pages and free-form notes. Steps 4 and 5 are not. Checked against parts of six chats from the Souls for Hire
and DC Souls projects. The projects' context files (13 and 7) have not been read.

## The problem

Prep that never gets said at the table isn't true yet. Long chats lose that distinction: an idea
from three weeks ago reads the same as something the players witnessed. GM Studio records how
settled each piece of information is, and uses that to decide what Claude gets told.

## Certainty

Every fact has one state. These are named states rather than a percentage, because each one
changes what the tool does with the fact.

| State | Meaning | What Claude is told |
|:--|:--|:--|
| `idea` | A possibility. May contradict other ideas. | Left out unless asked for |
| `prepped` | The current working truth. Free to change. | Included, labelled as changeable |
| `canon` | Established in play. Records the session. | Included as fact |
| `retired` | Dropped or replaced. Kept for history. | Left out |

Rules:

1. Only something that happened in play makes a fact canon. Claude can suggest it; the GM confirms it.
2. Changing canon is a retcon: the old fact is retired and linked to its replacement.
3. Being said is different from being true. If an NPC lies, it is canon that they said it. Whether
   it is true is a separate fact with its own state.
4. `known_by` records who knows a fact. A secret can be prepped, or canon and still unknown to the party.

## What the real campaigns added

| Seen in the chats | Change to the model |
|:--|:--|
| Claude guessed that Cassia's grandmother is Elder Maren; the next chat planned a Maren boss fight | `source: gm / claude / table`. Anything Claude invents starts as `idea` until the GM accepts it |
| The blight's cause changed, which reframed Carrissa's item, the petrified citizens and Spindra's vision | `depends_on`. Changing a fact flags everything built on it for review |
| Whether the thing hunting Petre is really gone: "even you don't know yet" | Open questions. Claude is told not to settle them. Kept as plain lines in the session's direction and carried to the next session until the GM removes them |
| The Heartwood Seed has three versions, depending on how the fight ends | Branches: prep tied to an outcome. Reconcile keeps one and retires the rest |
| The Soul Warden stat block went unused, then was picked up again for the next fight | Unused prep returns to a shelf instead of being lost |
| Vaeltharion / Vealtheron, Autumn Dusk / Autumndale | `aliases` on every named entity |
| In a chat titled "Session 6 prep", Claude says it is on session 7 prep | Sessions have their own id and date; chat titles are never trusted |

`known_by` held up as designed: Seravine being the client was still a GM secret after session 5,
and the player recap had to leave it out. So there are two exports: a GM brief and a player recap.

## Files

```
campaigns/<campaign>/
  campaign.md
  sessions/   threads/
```

Player characters and NPCs are threads with a different `type`, in the same folder. Factions and
locations can become types the same way.

Each file is markdown with YAML front matter. Facts live in the front matter because one NPC
usually has a mix of canon and tentative facts. The body is free-form notes, never treated as canon.

```markdown
---
type: thread           # thread (a story) | pc | npc. A file without a type is a story
title: Who really rules Autumn Dusk?
status: open            # open | dormant | resolved | dropped
last_touched: s15
links: [threads/vaeltharion]
facts:
  - id: f1
    text: The Lord of Autumn Dusk is imprisoned in the Cinders stronghold.
    state: canon
    session: s15
    source: table
    known_by: [party]
  - id: f2
    text: The imprisoned Lord is Vaeltharion.
    state: prepped
    source: gm
    replaces: f3
    depends_on: [f1]
  - id: f3
    text: Vaeltharion is only a representative of the Autumn Dusk court.
    state: retired
    source: claude
---
Loose notes go here.
```

Any thread can also have `aliases` and a `summary`. A player character has a `player`, and an NPC has a
`role`. The summary is the GM's own description, passed to Claude as a description and not as canon.
Links work both ways, whichever file holds them.

### Links and notes

Obsidian does this well, and it was considered as a replacement. The decision was to keep this app and
these files, and build the linking here.

- `[[Name]]` and `[[Name|shown text]]` work in notes, summaries and facts. A name is a title, an alias, a
  session's id or a file name, in any case. Titles and aliases win over file names.
- Backlinks are worked out from the files each time, never stored, so they can't go stale. Links in
  retired facts and in code blocks don't count.
- A name that several pages share is never guessed. The GM picks, and can settle it for that page, which
  writes the file into the link: `[[threads/maren|Gran]]`. A name nothing has offers to create the page.
- Renaming a page lists the links that would break, then updates them or keeps the old name as an alias.
  Canon keeps its wording: `[[New name|Old name]]`.
- Notes are saved on their own, as the GM types, without rewriting the front matter. If the notes in the
  file changed in the meantime, both versions are shown and nothing is overwritten.
- Notes are not facts. Only the chat on that thread's own page gets them, marked as unconfirmed. Session
  steps never do. Claude gets links as plain words.
- A `[[link]]` between two threads joins them for the idea chat, like an entry in `links`.
- Fields the app doesn't know are kept word for word, and the GM can add simple ones. This is only for the
  top level of a file: an unknown key inside a fact still makes the file unreadable, and it is left alone.
- A campaign folder holds everything about the campaign and refers to nothing outside it, so it could
  become its own repository. In Obsidian, links by title don't resolve, because it goes by file name.

Thread status and fact certainty are separate: an open thread can hold canon facts.
Factions also carry clocks. Each tick records its session and cause, and has a certainty state too,
since an off-screen move the players haven't felt can still be changed.

## The loop

Every session goes through six steps. Each step saves its result to files, and the next one starts
from those files instead of from the chat history. That is what keeps discarded ideas from leaking
forward: a rejected concept from step 3 is simply not in what step 4 reads.

| Step | What happens | Reads | Saves |
|:--|:--|:--|:--|
| 1. Interview | Claude asks the GM where the session should go: tone, goals, must-haves, who needs spotlight | Last debrief, open threads | Direction |
| 2. Threads | Claude suggests threads that fit, and says why: gone quiet, due to pay off, tied to a PC, clock about to fill | Direction, thread board, shelf | Chosen threads |
| 3. Concept | Review and iterate until the GM approves it | Direction, chosen threads, their facts | Approved concept as `prepped`; rejected ideas as `idea` or `retired` |
| 4. Prep screen | Scenes, NPCs, stat blocks, clocks and outcome branches, laid out for the table | Approved concept | Session prep |
| 5. Run | Prep screen beside a live chat that helps with changes | Session prep, canon, open questions | Table log |
| 6. Debrief | Review and codify | Session prep, table log | Canon, updated threads and clocks, player recap |

Steps 1 to 3 save to the session file, and each has its own gate:

- A new session can start once the last one has been debriefed.
- **Interview** saves `direction`. Claude's version waits in `suggested_direction` until the GM uses
  it. Threads and Concept get nothing until the GM confirms the direction, and editing it later
  takes the confirmation away.
- **Threads** saves `picks`, each `suggested`, `picked` or `passed`, with Claude's reason. A reason is
  a suggestion, not a fact. Claude can't reopen one the GM passed on. Concept is told only about
  picked threads.
- **Concept** saves a title, a summary and `pieces`. Each piece is one new thing the session adds, and
  the GM chooses: use it (`prepped`), keep it (`idea`) or drop it (`retired`). Pieces become facts
  only when the whole concept is approved, and none can be left undecided. The GM can change their
  mind and approve again until the debrief has settled the piece.

Step 5 has its own rules. Answers must be short enough to use mid-scene. Something Claude suggests
is not canon because it was suggested; the GM marks what was actually said, with one tap or a quick
note. The log is raw material for the debrief, not canon itself.

Step 6 goes through each prepped item: *happened*, *happened differently*, *not yet* (to the shelf),
or *drop*. Then it covers what was improvised, using the table log. Only this step creates canon.

## Between sessions

Every thread has a page that can be opened at any time, with no session in progress. The GM edits it
there, and can talk it through with Claude.

- That chat is told about the thread, its notes, the threads linked to it, open questions, and canon or prep
  elsewhere that uses its name or an alias. It is the one place Claude hears ideas, and only that
  thread's own. Retired facts are left out.
- Claude's suggestions wait in the chat until the GM keeps or dismisses them. A kept one becomes an
  `idea`. The GM can move a fact between `idea`, `prepped` and `retired`. Canon can't be made or
  changed there; that stays with the debrief.
- If a fact came from a session's concept, changing it here changes that plan too, so the two never
  disagree.
- Every session step is told who the player characters are and what is canon about them. Prep about
  a character is used in the concept only if the GM picks that character's thread.

## Where the chat runs

Inside the web app. The app runs the installed Claude Code in the background, one turn at a time,
using the GM's own sign-in.

- Each step has its own instructions (`app/Steps/<step>.md`) and its own conversation, so no step
  inherits another step's chatter.
- Claude gets no file tools. If it could read the folder it would find retired ideas; if it could
  write, it could create canon. The app sends it a brief and takes back proposals the GM confirms.
- This is for the GM's own use. Anthropic's terms don't let an app given to other people run on
  claude.ai sign-ins, so a shared version needs API keys. Only `app/Chat/ClaudeCode.cs` would change.

## First version

- Campaign files, with a session that knows which of the six steps it is on
- Skill instructions for each step
- Web app: thread board, prep screen, table log, debrief checklist
- GM brief and player recap

Build order: 6, then 1 to 3, then 4 and 5. The debrief comes first because thread suggestions are
only as good as the facts behind them. Debriefing a session that was already played also fills the
campaign with real data for step 1.

Later: Homebrewery export, then built-in AI.

## Importing the existing campaigns

Old chats don't reliably show what was played. Imported facts therefore start as `prepped` or
`idea`, with a source link, and become canon only when the GM confirms them. Session recaps are
the best source, but they mix what was played with Claude's own suggestions, so they need the
same check.

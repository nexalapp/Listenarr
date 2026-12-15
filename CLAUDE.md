# Fork context

This is `nexalapp/Listenarr`, a fork of `Listenarrs/Listenarr` used to manage a
personal audiobook library on an unraid NAS. It tracks upstream and carries a
small number of fork-only files.

Upstream's own agent instructions live in `.github/CLAUDE.md` (security rules,
review process, formatting, test conventions, layering). **Those still apply** —
this file only adds what is specific to the fork.

## Fork-only files — never PR these upstream

| Path | Purpose |
|---|---|
| `run.sh` | Task runner for the Docker dev environment (`./run.sh dev`, `logs`, `tests`, `sync_upstream`, …) |
| `deploy/unraid/` | Compose project + docs for the NAS deployment |
| `.github/workflows/deploy-image.yml` | Fast amd64-only image for the NAS, built from a PR head in parallel with its tests (`deploy-<ver>-<sha7>`) |
| `.github/workflows/fast-check.yml` | The checks a deploy waits for: backend and frontend tests as two parallel jobs |
| `deploy/unraid/deploy.sh` | `deploy.sh <pr> [<pr>…]`: wait for fast checks + image, merge, pin, restart the NAS, then open the pin PR |
| `CLAUDE.md` | This file |

Everything else should stay mergeable with upstream. When a fix is general, open
a PR against `Listenarrs/Listenarr` rather than only landing it here.

## Fast deploys

`deploy-image.yml` builds `ghcr.io/nexalapp/listenarr:deploy-<version>-<sha7>` for
amd64 only, with a layer cache, from every PR to canary *while its tests run*
and from every push to beta. It computes the version canary will assign from the
PR's label and passes it to `dotnet publish`, so the image reports the merged
version. `fast-check.yml` runs the backend and frontend suites as two parallel
jobs on the same PR head. `deploy/unraid/deploy.sh <pr>…` does the whole flow:
wait for the fast checks and the image → merge → pin `deploy-<version>-<sha7>`
in `deploy/unraid/docker-compose.yml` → `docker compose up -d` → wait for
canary's bump → open the pin PR. About five minutes from PR to live.

Upstream's `run-tests.yml` (format check, lint, layering, Windows) still runs on
every PR but the deploy does not wait for it: check it after the deploy and fix
forward. No beta merge is needed to deploy; upstream's `beta-<version>-<sha>`
images still publish and remain valid pins, they just take ten minutes longer.

## Branches and release channels

Upstream's model, which the fork follows:

| Branch | Role | Publishes |
|---|---|---|
| `canary` | Alpha — all feature work | `:canary`, `:canary-<version>` |
| `beta` | Release candidate | `:beta`, `:beta-<version>`, `:beta-<version>-<sha>` |
| `main` | Stable — tag `v*` triggers it | `:stable`, `:latest`, `:<version>` |

Images publish to `ghcr.io/nexalapp/listenarr` (public, anonymous pull works).
Docker Hub and ATCR tags in the workflows point at upstream-owned namespaces;
their logins fail under `continue-on-error` and those push steps skip. That is
expected on the fork, not a broken build.

### Merging to canary requires a labelled PR

`canary.yml` fails on any push that is not a merged PR carrying exactly one of
`patch` / `minor` / `major`. Direct pushes to `canary` will not build. The label
drives the version bump, which is what keeps published version tags immutable —
without a bump, a re-release silently overwrites the previous tag of the same
name.

The bump itself is automated: `canary.yml` writes the new version to the csproj,
syncs `fe/package.json`, then opens, labels, and auto-merges a version-bump PR
using `secrets.GH_PAT`. The merge commit is prefixed `[skip ci]` so it does not
re-trigger.

`GH_PAT` is a fine-grained token on the repo with Contents, Pull requests, and
Issues set to read/write (labels are issue-scoped, hence Issues).

## Key decisions

**Jobs are not parallel or serial; they contend for things, and a place goes to
whoever is finishing something.** A lane is one contended thing — two reads of
abook.link, four indexer queries, two Audible requests, the GPU, the local CPU, one
job per book. `ILaneRegistry` holds the limit where nothing else did and watches where
something already does (the GPU by `IEnhancerWorkerBroker`, thanks by their hourly
budget, NZBKing by its token ledger), each observed lane lending a probe so
`GET /system/tasks/lanes` can say what is in it. Places are *not* first-come-first-served:
a monitored book whose download failed and needs another source was queuing behind two
thousand availability checks for books nobody has asked for, so `PriorityGate` serves
`LanePriority.Finishing` before `Exploring`, and the six workers that go looking for new
books declare themselves `Exploring` through `RunPeriodicAsync`. The priority is ambient
(`LaneWork`) because it is known only at the top and needed only at the bottom, with
`ISearchService`, the abook browser and the metadata clients in between, none of which
has any business carrying it.

**Descriptions must be embedded in the file, not written to Plex's database.**
The original problem was audiobook descriptions not appearing in Plex or
Prologue. Plex populates an album summary *only* from the MP4 `desc` atom — it
ignores ID3 entirely, and ignores `©cmt` and `TIT3` even in MP4. Writing to
Plex's database was rejected as a fix because the metadata has to survive
outside Plex.

**Deploy a built image to the NAS; never run over SMB.** The app runs on the
server itself against local disk. See `deploy/unraid/README.md`.

**Pin an immutable tag, never a rolling one.** `:canary` and `:beta` move.
`:beta-<version>-<sha>` and `:<version>` do not. The deployed tag lives in the
compose file *on the NAS*, which is the one the server reads; rolling back is a
one-line edit there followed by `docker compose up -d`. `deploy.sh` writes the
pin into the repo's copy only to send it, and puts that copy back: committing
the same line to canary would keep a second, staler record of what is running,
and the PR it needed was one more merge after every deploy.

**The library mount is read-write, as of 2026-09-01.** It started `:ro` while the
existing library had not been validated against the scanner. Conversion is what
required the change: it encodes to scratch outside the library and then publishes
the m4b back in through `FileMover`, so a read-only mount fails at the last step,
after the whole encode has been spent. Imports need it for the same reason.
Renaming can now move any of the 439G, so a naming-pattern change is no longer a
cheap experiment.

**The bundled ffmpeg is BtbN's 8.1, not johnvansickle's release.** johnvansickle
publishes 7.0.2 as "release" and a git build older than that; 7.0.2 cannot open a
decoder for xHE-AAC at all — "Function not implemented" — so a book posted in it
can be neither listened to, audited nor converted, and its jobs fail with a
message naming no cause. Measured on such a file: 7.0.2 produces nothing, 8.1
produces audio (complaining about some packets and decoding the rest), which is
what those features need. Pinned to the 8.1 line rather than master so a deploy
does not follow a moving build.

**ffmpeg is enough for M4B; m4b-tool is not needed.** Verified by inspecting the
bytes ffmpeg produces: it writes the `desc` atom (the whole reason for this fork),
`chpl` Nero chapters *and* a QuickTime chapter track, and `covr` cover art. What
m4b-tool would add — libfdk_aac, silence-based chapter splitting, an AAC remux
path — is irrelevant under a 128k cap, for one-file-per-chapter sources, and for
MP3 input. It would cost a PHP runtime plus mp4v2 in an image that has neither.

**Conversion uses ffmpeg's concat *filter*, never the concat demuxer.** The
demuxer adopts the first input's sample rate and channel layout for the whole
book — a 44.1kHz stereo chapter after a 22kHz mono one is silently downmixed,
with no error — and its output drifts from the nominal duration, walking the
chapter marks out of sync over a long book. Measured: 110ms of drift over two
files through the demuxer, 0ms through the filter.

**Conversion handles both shapes: multi-part files and one merged chaptered MP3.**
Files with no marks of their own get one chapter each, ordered naturally. Files
that already carry ID3 CHAP frames keep those marks, offset by whatever plays
before them; ffprobe reads them, so nothing is lost. The two mix freely in one
book.

The merged-MP3 case is the one that matters for this library: every one of its
375 MP3 books is a single already-chaptered file, so a converter that ignored
embedded marks would flatten all of them to one chapter. It is also the most
valuable case, because ID3 cannot carry `desc` at all and MP4 can.

**Tag values come from the naming-pattern language, not a bespoke formatter.**
The album tag has to mirror the folder name, so it uses the same templates and the
same empty-token collapse: `{SeriesBrackets} {Title}` renders
`[The Expanse 2.7] Drive` for a series book and `Drive` for a standalone, with no
conditional. `{SeriesBrackets}` reads every `AudiobookSeriesMembership`, which is
what produces the double-bracket `[Enderverse 07.5][Ender's Saga 1.1]` form the
library's cross-series books carry and the primary series alone cannot. Tag
rendering skips path sanitisation — a tag may hold a colon, a slash and, for a
blurb, paragraph breaks.

**One planner decides every tag value, for tagging and for conversion.** Two
renderings of one mapping would eventually disagree, and converting a book would
then produce different tags from enriching it. `AudiobookTagPlanner` is the only
place a tag value is decided; conversion resolves through it against an empty set
of existing tags.

**The audit's identity is the audio's length, not the file's.** A tag write rewrites the
container — new size, new modification time — without touching a second of audio, so an identity
built from size and time threw away a good transcript *and* lapsed the acceptance every time a
narrator was corrected. The duration survives it, costs nothing to read (it is already on the
file's record, so `CurrentFileIdentity` no longer touches the disk), and is the better question
anyway: two recordings of a book practically never run to the same second, while a re-encode of
the same audio does and keeping its transcript is right. Rounded to whole seconds, because a
rescan with a different tool can shift a duration by milliseconds and that must not cost a
re-listen. Identities written the old way — `length:lastWriteTicks` — cannot be compared with a
duration or recovered into one, so they are taken at their word: every acceptance already given
holds, and every transcript already taken is kept provided the model and listening version still
agree. Those books alone would not notice a recording swapped in afterwards; they leave the
bridge behind the next time they are audited.

**ffmpeg cannot write this library's tags. TagLib# can.** The mov muxer writes
only the keys it has standard atoms for and drops the rest silently — `SERIES`,
`SERIESPOSITION`, `ASIN` and `sort_album`, which is exactly the set the library's
files carry. `-movflags +use_metadata_tags` appears to fix that and does not: it
writes QuickTime **mdta** metadata (a `keys` table plus an index-addressed `ilst`)
rather than the iTunes `----` atoms players read, *and* it drops cover art
outright. ffprobe reads both forms back under the same names, so a round-trip
check alone cannot tell them apart — assert on the bytes. Tag writing is therefore
a byte copy plus a direct atom edit through TagLib#: audio, chapter tracks and
cover art survive by construction. Conversion still encodes with ffmpeg, because
only ffmpeg writes the chapters, then applies the tags the same way.

**Publication cannot overwrite, so a tag write removes the original first.**
`FileMover.PrepareActionForRegistrationAsync` treats an existing destination as a
resumed publication of the *same* bytes and refuses when the content differs — a
replacement is exactly that case. The rewrite is recorded against the job
*before* the original is removed, so a crash in the window leaves a durable row
naming the book's only copy; the scratch sweeper is forbidden from touching a
file in that state, and the next attempt publishes it before doing anything else.
This is only defensible because the copy is verified first: same audio, same
chapters, same cover, every written tag read back.

**Automatic tagging hangs off scan completion, next to conversion.** Both import
paths converge there. A book conversion accepts is not also offered for tagging,
because the conversion writes the tags itself. A re-run is free: the planner finds
nothing to write and no file is opened.

**Credits are hunted for in short windows, walking past whatever is in front of them.**
Measured on The Barsoom Project, one offset and three lengths: from 2.7s a seventeen-second
window read its announcement, a thirty-second window returned *nothing whatsoever*, and
eighty-eight seconds returned the prologue with the announcement missing. So the credits
window is 20s, not the 90s one the rest of the audit uses. And one offset is not enough: the
pause rule stops where the ident ends, which on that book is exactly where nine seconds of
music begin, so every window from there is "[music]" and nothing else at any length. Eight
seconds further in whisper reads the title, both authors and the narrator — none of which is
spoken anywhere else in the recording. Nothing measurable distinguishes a music bed from a
pause (silence detection cannot see music, being loud), so `OpeningIdent.CreditsProbes` walks
in by eight seconds at a time up to forty and stops at the first window that reads like
credits. The offset that worked goes on the identity so the hunt happens once. The long
opening window always starts at zero: it used to start after the ident, which lost the first
thing said and made re-listening stack copies of the passage it had just re-read.

**The walk keeps going only while it hears noise, and sweeps a minute at a time to five.**
Close in it steps by eight seconds, because a credit read across a seam would be cut in half.
Past forty seconds it takes one probe a minute out to five minutes: Fantastic Beasts: Makers,
Mysteries and Magic is "(music)" at nought, two hundred and four hundred seconds, so forty
seconds does not clear a long open. The sweep skips audio, which is the trade for reaching
five minutes in five decodes; `listenFurther` steps by the window instead and covers every
second, and is asked for by hand. What decides whether to carry on is
`OpeningIdent.NothingButNoise`: a window holding only whisper's marks — "[Music]",
"(eerie music)" — said nothing, so the thing in front of the credits has not finished, while
real speech that is not a credit means the book has started and there is nothing ahead to
find. Without that test every unannounced book in the library would pay ten decodes an audit.

**"Listen further" is a job kind, not a flag on a row.** `TagJobKind.AuditFurther` runs the
same audit with `listenFurther`, which steps the credits walk by the window instead of sweeping
a minute at a time, so nothing is skipped out to five minutes. It is a button on a book's
transcript panel and never automatic: it costs a decode for every twenty seconds of the first
five minutes, which is the wrong default for a library of 1,240. Both kinds share the audit's
deduplication key, so a longer listen cannot be queued beside an ordinary one and race it. The
`Kind` column holds 16 characters and stores the name, so appending a member is safe and
renaming one is not.

**Front matter is not the book starting.** The walk's first stop rule was "any words mean the
story has begun", which is wrong twice for a book opening on a foreword: the foreword is not the
story, and a recording that announces itself after one never gets its chance. `FrontMatter`
splits the two — a heading that stands before the book ("Introduction.", "Author's note") says
carry on; a division of the work ("Chapter one", "Part two") says stop, because nothing is read
in front of the credits after that. A bare "One." is not a division: it is as likely to be a
sentence. Crawling a five-minute introduction twenty seconds at a time would be sixteen decodes
of the same prose, so where the file carries chapter marks the walk steps straight to the first
one past the front matter and looks there instead — one decode at a known offset. That mark is
allowed as far out as ten minutes, further than the blind sweep gives up, because Dealing in
Futures' introduction ends at 331.7s and that is the case it exists for.

**Hearing nothing is not a mismatch.** A mismatch says the record is wrong, and that claim
needs a recording that named some *other* book. When nothing matched and nothing was credited
either, the verdict is `inconclusive` — the recording may never name itself, or whisper may
never have read the part where it does. Fantastic Beasts is the honest case: every
twenty-second window of it is "(music)", half an hour in as much as at the start. Those books
stay in the Tags page's issue filter, labelled "Unclear" rather than "Different book", so the
distinction is visible without hiding them.

**whisper returns windows it did not read through, and says nothing about it.** It reads
a window in thirty-second chunks, and a chunk opening on something it cannot make words of
— music, a shop ident, a lone heading — costs the rest of that chunk and sometimes the ones
after. It does not error: it returns a short transcript, or the previous phrase again with
its timestamp stretched over the part it dropped. Measured on The Barsoom Project's closing
ninety seconds, which carry its production credits behind twelve seconds of music: whisper
gave up at 37.1s, said "to life." across the next sixteen, then nothing until the last
three. Fed the same audio from 37.1s it read every line, including the only place either
author is named aloud. The book's opening does it twice, yielding "This is Audible." and
"Prologue" for sixty seconds. So `TranscriptStall` reads the segment *times* — the only
evidence of this — and the transcriber listens to the rest of the window again, once, and
keeps the second reading only when it says more. A judgement made on the words alone can
never recover from it, which is why `AudioAuditFileIdentity` carries a listening version
beside the model: the model says which ears listened, not how well they were made to.

**A file with no chapter marks is chaptered from the audio, and a pause is never a
chapter by itself.** `ffmpeg silencedetect` (one decode, minutes for a long book)
finds every pause; the long ones, plus any marks the file already has, are the
candidates. Three sources then say which candidates are chapters, and they check
each other: the edition's list (Audnexus) is laid over the pauses at whatever
constant offset makes most of its marks land (`EditionAlignment`), the narrator is
listened to for ten seconds after each candidate (`ChapterDiscoveryPlanner`), and a
numbered announcement at an edition mark that names a *different* chapter vetoes the
edition — the narrator is reading another list. Announcements need three among the
pauses and climbing numbers before they are believed; a CD rip whose tracks gave up
only a chapter or two goes through the same discovery, because its tracks need not
fall on the chapters. Whole-book transcription is deliberately not a tool here:
`ITranscriber` is a start and a length by contract, a ten-hour transcript would cost
hours of the NAS's CPU, and the heading still has to be found at a pause afterwards.

**The whisper model is the floor everything else stands on, and `base.en` is not
it.** Measured on this library, `base.en` mangles exactly what the audit reads:
Tchaikovsky as "Chikovsky", Adjoa Andoh as "Adwanda", Ann Leckie as "Anne Laki",
Freida McFadden as "freedom McFadden". Worse, given an ident over music it invents
a sentence and loops on it — one book introduced itself nine times as "a book
called The New World" — and the parser read that as a title and called the book a
mismatch. `medium.en` hears all of those correctly and every one of those books
then passes. Roughly 70s per book against 20s for base, which is the price. Do not
diagnose a credits-parsing failure without checking which model took the words.

**A better model means listening again.** A stored transcript is reused while the
files are unchanged, so the model that took it belongs in its identity
(`AudioAuditFileIdentity`). Without that, changing the model changed nothing for
any book already audited and the better model was never asked — a re-run silently
re-judged the old words.

**The audit verdict is persisted by name, not by number.** `HasConversion<string>()`
means the enum member name *is* the stored value, so renaming one orphans every row
holding the old name: EF cannot map it back and throws on any query touching that
audiobook, which took the library page down for as long as it took to notice.
Renaming one needs a data repair in `RepairPostMigrationData` — not a migration,
which `MigrationProvenanceArchitectureTests` forbids from carrying SQL — and the
name list in `AudioAuditVerdictPersistenceTests` updated with it.

**A runtime gap is not a usable signal; how the book *ends* is.** Flagging any
disagreement between the record's runtime and the audio fired on 56 books, of which
19 had *more* audio than claimed, 11 were within a tenth, and 14 sat in the band
where an abridgement and a slower reading cannot be told apart without listening.
None of that is actionable. What separates the cases is the closing, which is
already transcribed: a complete recording ends with a publisher's credits, a
truncated one stops mid-clause. Ender's Shadow runs 6h26m against a record of
15h42m and closes with a proper outro for an abridged imprint — nothing is missing,
the record describes another edition. Chapter marks running past the end of the
audio are the other half, and are free to check.

**An embedded title only names a chapter when it distinguishes the file.** Parts
split from one book commonly all carry the book's own title tag, and preferring
it named every chapter identically. A title shared by more than one source falls
back to the filename; a lone source keeps its own title.

**Conversion writes outside the library, then publishes through `FileMover`.**
`BackendArchitectureTests.LibraryFilesystem_HasNoListenarrScratchNamespaceProtocol`
forbids a scratch namespace in the library filesystem, and a half-written encode
beside the book is exactly what that prevents — nothing reading the directory can
tell it from a real file.

**Conversion hooks scan completion, because that is where the two import paths
converge.** The download path goes through `IDownloadImportService`; the
manual/library path does not (`ManualImportController` composes its own
dependencies). Both finish by calling `IScanQueueService.EnqueueScanAsync` with
the audiobook. Hooking file registration instead would fire once per file and put
a side effect inside the registration lease's rollback path.

**Parsing is derived from the configured naming pattern, not hardcoded.**
`PathMetadataParser` previously used a fixed regex that could never match the
folders the renamer produces under the default pattern. It now builds a matcher
from `FolderNamingPattern` (see `NamingPatternFolderMatcher`), so scanning reads
back the layout renaming writes.

**abook.link is two forums, and a topic number belongs to one of them.** On 2026-12-05 the
forum moved to a new one (Flarum) at `abook.link` and left the old one (SMF) at
`old.abook.link` as a frozen archive. The new forum was built from the old one's posts and
*renumbered every one*: the old forum's topic 107230 is the new forum's 94704, and the new
forum's 107230 is a different book. So a reference always carries its forum
(`AbookTopicRef`: a bare number is the old forum's, `new:<id>` the new one's), and each is
read, thanked and fetched on the forum that numbered it. What survives the move is the
subject line and the creation time to the second; boards keep the old board's number at the
end of their slug (`science-fiction-7`); thanks given on the old forum arrived as likes, so
those posts are already open; **edit dates did not come across**, so a post re-upped years
after it was first posted reads on the new forum as its first posting. That turned out to
cost nothing: of 59 books a free index held on 2026-12-05, none sat in a post the new forum
dates past the 1000 days the longest of them keeps, and one past 700. What the indexes hold
is in posts made recently, not in old posts edited.

**The new forum's search wants every word, and that is the better search.** Measured on 40
books the old forum had found, the same query to both: the new forum returned 1.9 hits a
search, 69% of them the book; the old one 18.2, 7% of them the book. All 100 posts looked
for across two samples exist on the new forum. Two things empty a search there. A word with
an apostrophe in it finds nothing at all - "Lich's", "O'Brien" - so an apostrophe is sent
as a space. And any word the post lacks sinks the query, so a record's whole title with an
Audible subtitle on it finds nothing where `SuggestionReleaseMatch.QueryFor`'s main title
does: compare the forums with the query the app sends, not with the record's title.

**One grab flow, two gates.** What differs between the forums - opening a post and pressing
thank - is `IAbookReleaseGate`, one per forum, keyed by `AbookSite`. When a thank is worth
pressing, the hourly budget and which indexes are asked stay in `AbookGrabResolver`, once.
Which forum is asked for what is configuration: an `AbookRouting` section in the appsettings
file with `Search` and `Boards` each `Old` or `New`, read on every ask.

**A prepared release carries its archive password, because the send never opens the post.**
Preparation resolves a post to an NZB address ahead of time and the grab sends from that
address. Until 2026-12-02 the grab resolved the post again anyway, which is where the
password came from; the fix that stopped the second resolution (66,652 of them in a day)
also stopped the password, and nothing noticed. From that day 0 of 115 downloads were sent
with one and 47 came back WARNING/PASSWORD, each then blocked as a bad release - about four
posts in ten give a password. `PreparedNzb` keeps the two together in the column that held
the address (no migration: an address by itself reads as "password never recorded", which
is not "needs none"), `DownloadSourceDescriptor.ArchivePassword` carries it to the resolver,
and a release prepared before this reads its post once when it is grabbed. A password
failure is evidence about what was sent before it is evidence about the release: check
`to NZBGet with an archive password` in the log before blaming an index or a parser.

**The new forum answers a lapsed sign-in as a guest, without an error.** A guest's answer to
a search or a listing is a 200 with an empty list, to a discussion 404, and to its own
`/api/abook/*` routes 403 (not the 401 its guide describes). An expired token therefore
looks exactly like "nothing was posted". `FlarumAbookClient` does not believe an answer a
guest would also have got until a members-only request has shown the session live, and a
sign-in the forum refused is not repeated for an hour, because five wrong passwords in a
minute lock the login. It is talked to through the API the operators published for members'
own scripts (`POST /api/token`, then `Authorization: Token`), not by reading its pages.

**Which index was asked about which release is a table of its own, and the absence of a row is the fact that matters.**
A release row keeps how the last attempt ended, in a sentence - "no free index holds
this" - which cannot say which indexes that was. So when an index is added, or one that
was down comes back, the only way to learn which books it had never been asked about
was to ask about all of them again. `ReleaseIndexAsks` holds one row per release per
question per index: `Search` is the availability check asking an indexer by title,
`Resolve` is preparation asking an NZB index by a post's search string. Answers are
names in a column (`Held`, `NotHeld`, `Incomplete`, `PastRetention`, `Unreachable`,
`NotAsked`), not a converted enum, for the reason the audit verdict gives above.
A release that is given up on is written a row for *every* index in the chain,
`NotAsked` with the reason where the chain was never reached, so that no row means one
thing only: the index arrived afterwards. `ReopenUnaskedAsync` looks for exactly that
and puts the release back to be resolved - twenty every half hour, because each is a
post read at the forum - and since the pass that follows writes the missing rows, a
release comes back for a new index once and not on every pass. A release with no rows
at all is *not* put back by that: it was given up on before anything was written down,
which is every release written off before 2026-12-06 - some 3,400 - and "unknown" is
not "known to be incomplete". Those gain their rows at their own thirty-day check, or
sooner through `POST /autograb/indexes/reopen-unrecorded`, by hand. A record that nothing
was learned never overwrites an answer about the same payload: "NZBKing does not hold
this" was bought with a token and must survive the next pass on which NZBKing may not
be asked. `GET /api/v1/autograb/indexes` is the count per index, and
`/autograb/indexes/releases?index=…&answer=NeverAsked` is the list to hand a new one.

**A row keeps when the index last answered and, apart from it, when it was last asked.**
`RecordedAt` is the time of the answer held; `LastAskedAt` is the time of the last request,
whatever came of it. They differ exactly when it matters: an index asked again that does
not answer leaves its earlier answer standing, and one time for both would either date a
stale answer as fresh or lose the fact that it was tried. Null means no request has ever
gone - passed over, ruled out by retention, or carried over from before the record. It is
the latest of each and a count, not a log of every attempt.

**"Off" for NZBKing is asked by the class every request goes through.**
`PrepareReleasesMayUseMeteredIndexes` keeps *background* work from spending its tokens, and
by design never stopped a grab made by hand - so with the site offline from 2026-11-30 that
path went on asking it, about 2,800 failed requests a day until the timed backfill was
fixed and two on a day when it had been "off" for a week. `NzbKingEnabled` is the other
thing: nothing is sent at all. `NzbKingApiClient.IsSwitchedOffAsync` is consulted before the
outage circuit and before a key is leased, so a search and the daily keep-alive both stop
there and no access is recorded against a key that was never used; `NzbFileDownloader`
refuses an NZB held on nzbking.com; the resolver reports `NotAsked`, which leaves a release
waiting on the index instead of written off by one that was never asked. The outage circuit
could not do this job: it lives in memory and every deploy forgets it. The cost is stated in
the setting's own words - NZBKing deletes a key unused for a month, and the keep-alive is
one of the things that stops.

**Another book of the same upload is not this one.** A series is posted under one code and a
number - `code_02` - and its subjects on the index are `code_01.7z`, `code_02.7z`, and so on.
The matcher asked only for the code's longest segment, which every one of them carries, so
thirteen hits passed for each of twelve Miss Fortune posts and `SelectBest` took the largest
every time: one NZB went to NZBGet under twenty titles, and in November book two of Animus
and book four of Hybrid Helix were imported as book one of each. Size cannot settle it -
two of those books state the same 200MB and the same runtime - and nothing needs to: the
right hit is the one whose subject writes the code out whole. So a whole-code hit is the
release and excludes partial ones (`Filter`), and a subject laid out like the code with
something else in the other segments is a sibling (`IsSibling`), part counters
notwithstanding - `code_03.7z [02/13]` is not book two. The resolve response lists each
attempt's hits by size, date and an *outline* of the subject, never the subject, because it
carries the search string; that outline is what showed this in one request.

**A block is the same release only when the search would call it the same.**
`AddAsync` compared the title alone while `BlockedReleaseMatch` - what the search asks -
compares the title and the size. A second posting under one title at another size was
therefore taken by the search as a different release and recorded by the failure as
one already blocked, which blocked nothing: Invisible Monsters is listed four times
under one title, and its 69MB posting was sent to NZBGet 3,279 times in 23 days, once
every six minutes. And lifting a block has to make the book due again
(`ReleaseUnblockService`), because the failure that made the block also rewrote the
book's stored answer to "held by nobody, ask in a week".

**A piece of a post is not the release, and the post's own size is what says so.** An index
can hold one file of a post - a recovery volume, the first archive - as a collection complete
in its own terms. Measured 2026-12-06 on what Binsearch had made ready: 1 MB held of a post
stating 478, 20 of 689, 77 of 259, and of the forty most recent only two ever produced a book,
while NZBIndex called the same posts incomplete. `NzbResolverChain.WholeOrPiece` turns away a
hit whose complete matches sum to less than half the stated size and asks the next index. Half
because nothing whole falls near it: 4,722 imported downloads ran 0.9-1.3 times the stated size
almost without exception. The sum, not the chosen hit, because Binsearch's NZB is assembled
from every part that matches. No stated size, or an index that gives none, judges nothing.

**A list offering a book under another ASIN is offering the same book.** The library add knows
an edition by ASIN or ISBN - right for a person adding a second edition on purpose, wrong for a
followed list, since Audible issues one book an ASIN per region and re-release. Seven of
thirty-three books about to be grabbed on 2026-12-06 were already there, five to fetch the very
release that had failed for the first record, because the blocklist is per record.
`LibraryLookAlike` asks for the same title, an author in common, and narrators and series
number that agree *where both sides give them*: that last is what separates Animus 10
"Invasion" from Ascension Myth 11 "Invasion", which share an author. Missing data is never a
difference - the library's own records are the barest. The offer is settled through the
existing record (so its blocklist decides) and then retired, or it comes round every pass.

**An import that gives up blocks its release, under its own reason.** It used to leave a blocked
import and nothing against the release: the book stayed wanted with that release stored as
ready, it was sent again, the client discarded it as a copy, and "Duplicate" replaced the row
and the reason. `ReleaseBlockRecorder` is the one step the monitor and the import both use;
the import records `ImportRefused` with its own message. The end state is the one that was
already reached, without the wasted grab and the false label - which is also why a refusal
caused by something local is not treated differently here: it was being blocked before, too.

**The own index is read from the operator's news provider, and it keeps files, not articles.**
Nobody else's index is the source: an indexer is a copy somebody made of the same header
listing every provider serves, and for `alt.binaries.mp3.abooks` nobody keeps a full one (free
indexes: about a year; the two private indexers: 1 of 20 posts) while the provider still holds
80-96% of posts one to six years old. `UsenetIndexWorker` walks the group's overview newest
first, then back. A file is ~38 articles, so only the file is kept - subject, poster, and the
run of article numbers its parts sit in - and the message-ids are read again from the provider,
for that run alone, when an NZB is written (`UsenetIndexSearch.WriteNzbAsync`). The index lives
in its own SQLite file (`database/usenet-index.db`): derivable, bulk-written, not worth a
migration or a backup.

**The own index is a row of the indexer list, of implementation `UsenetIndex`.** It began
beside the list - its login in `config/news-server.json`, its screen first in the Auto-grab
panel, then in a section under Settings → Indexers, then as a hand-drawn card and a
pseudo-type in Add Indexer - and at each move the operator asked why it was not simply an
indexer ("Why isn't it stored as an indexer if it is going to act like an indexer?",
2026-12-07). There was no good reason: a thing that is an indexer everywhere a person meets
it and something else in storage has to be explained at every one of those places. So it is a
row. What a row has no column for - host, port, TLS, username, password, group, and whether
the group is being read - is in `AdditionalSettings` under `news_*` names (`UsenetIndexRow`),
the way abook.link's login is. `news_password` is held protected, and
`UsenetIndexRow.Shown` takes it out of every response whoever asks: the general redaction
only hides secrets from callers who are neither on the LAN nor administrators, which on this
server is nobody, and the first deploy of the row handed the encrypted password to the
browser until that was noticed. `Url` is written from those settings on every save
(`nntps://host:port`), so the list shows an address that cannot disagree with them. There is
one own index: a second is refused, with the reason.

**The form does not decide three things about that row** (`UsenetIndexRow.Seal`): an empty
password field means the one already held; the group stays what it was unless named; and
whether the group is being read is never taken from the form, because it would be the value
from whenever the page loaded and saving a rename would switch a stopped read back on. A new
row is never reading. Reading is switched on from the card, by a person, after measuring.

**The parts that live for the whole process read the row through `INewsServerSettingsStore`**
(`IndexerNewsServerSettingsStore`): the worker, the resolver and the NZB writer are
singletons and the row is in a scoped database, so the store opens a scope, and keeps its
answer for two seconds because the worker asks between every stretch it reads. A row switched
off is no server at all to them - not read from, and what has been read not offered, since a
release found could not be fetched (`UsenetIndexActivity.HasServer`). The old file is carried
into a row the first time the row is looked for and then deleted, row or no row: a file left
behind would bring back a server the operator had deleted.

**The login is taken from NZBGet only when a person presses for it.** It was first typed-only,
on the reasoning that the download client's configuration is another program's secret; the
operator's answer (2026-12-07) was to ask why they should retype what the server already
holds. So the indexer form has "Copy the login from NZBGet and save": the app asks NZBGet's
`config` call with the login it already sends downloads with (`NzbgetNewsServerSource`),
picks the lowest-level server in use - the main account, not a fill account sold by the
gigabyte - and writes it to the row, making the row if there is none. It saves rather than
fills the form because the password cannot pass through the browser. Nothing does this
unasked, and nothing logs or returns the password. SABnzbd stars its passwords out, so with
it the login is typed.

**The own index is searched by title like any indexer, on subject lines alone.**
`UsenetIndexSearchProvider` asks for the title's words (the author's surname too when the
title is one word), and gathers the files that carry them into posts: by poster, split
wherever the run of article numbers breaks, because one person posts every book of a series
and a title's words are in all of them. Only whole releases are offered. A post under an
obscured name is not found this way and is not guessed at - it is reached through the forum
post that gives its search string, as before. A new row has automatic search **off**: the
match is a subject line, the scorer rates quality and not identity, and nothing had been read
from the real group when this was written, so how often a subject names the right book is
unmeasured. Tick it once that has been seen. A title result's address carries an article of
its post (`&a=`), any article of it, so the address survives the read adding files in front.

**The own index has a Suggested tab, and its sections are genres.** A chart has categories
and a forum has boards; a newsgroup's listing says a subject, a poster, a date and a size.
What a post is about is known only after the catalogue lookup, so this source is read as one
*stream* (`IDiscoverSourceReader.Stream`, read under the section id `posts`) and a book is
*shelved* afterwards under the first followed genre it carries (`GenreSections.Shelve`) - one
shelf a book, or the badge counts it twice and a run is offered it twice. Shelving moves the
row: a looked-up post stands under its genre's own section id, and one in no followed genre
stays under `posts`, so drawing the tab never reads back the mass nobody follows. A genre's
id is a number made from its name, because a followed section's id has to be one. Following
any genre means "read the stream"; changing what is followed re-shelves every row and prunes
nothing, or every post is read and looked up again. A post the catalogue does not know goes
under "Not in the catalogue", which is its own section so it can be left unfollowed.

**The page count is per section for every source, and for a stream that means per genre.**
A genre cannot be read to a depth - a post's genre is known only once it is looked up - so
the stream is read on until every followed genre holds its pages of its own books, twenty a
page (`IDiscoverSourceReader.BooksAPage`, `DiscoverRefreshService.Streams.cs`). The first
version counted pages of the stream, shared by all genres: five pages was a thousand posts
whatever was followed, and a genre little is posted in got a handful. A narrow genre costs
far more reading than a broad one, so the stream has its own ceiling (`MostStreamPages`) and
a background cycle looks up ten of a stream's posts, not one. Because a looked-up post has
left the stream's section, a page read again is filtered against every id the source holds
(`GetExternalIdsAsync`) before it is stored - otherwise each re-read of the first page adds
the same posts again and spends their lookups again.

**Almost nothing posted to the group lately names itself, so the own index's tab is nearly
empty and its worth is as a resolver.** Measured on the first real read (2026-12-07, the
newest seven weeks, 11,320 posts of 20 MB or more): eighteen carry a name written to be read.
The rest are a generated run of letters and digits - the search string a forum post gives out -
so the names live on the forum and only there. The 77% measured beforehand came from NZBs kept
over the years and did not describe what is posted now; whether older stretches name
themselves is known only once the read reaches them. `UsenetPosts.ReadsAsWords` was first
"two runs of three letters", which any generated name satisfies: it listed 54% of those posts
as books and spent a catalogue lookup on each. It now takes a name apart at its punctuation
and counts only pieces that are letters alone and cased as a word is. What the loose rule let
in is cleared by the tidy the refresher runs once after each start
(`TidyStreamOnceAsync`, `IDiscoverSourceReader.StillLists`), which also puts back any row
left standing under the wrong section. Do not judge a name rule by a round trip through
fixtures written to look like names; print the shapes of real ones (`group-names-shape.py`).

**A listing tells one post from the next by its wording, not by its poster alone.** A search
knows which files it wants; a listing does not, and 290 of 7,008 posters account for two
fifths of the releases, their next book following the last within ten minutes more often
than not. What a post's files share is either the text in front of the quoted file name or
the file name's stem, so two files of one poster carrying either are one post
(`UsenetPosts`). Measured on 11,397 kept NZBs, each one release: 77% name themselves, 89% of
those come out in one piece, 11 of 822 different books posted within the hour by one person
would be joined. A post named to say nothing is not listed - it stays reachable by its
forum search string. The scripts that measured this print shapes and counts only
(`release-shape*.py` on the NAS); do not print subjects.

**A page of that tab is a count of files, and a page the index has not reached is "not
yet", not a failure.** A post belongs to the page its newest file falls on, read with a
margin either side so one lying across the edge is gathered whole. A deeper page is asked
for once, so it is not given out half full while the read is still walking back
(`DiscoverPage.Waiting`): nothing is recorded for it - not the page count, not a reason the
tab would call "Last fetch failed", and not the time of the last read, which is what brings
the first page round again.

**A book listed from a forum post has that post for its release; the check reads it and
searches for nothing.** The Newly posted tab knows which post each book came from, and the
check did not use it: it searched the forum for the book's title and author and wanted a hit it
could be confident of. Measured 2026-12-08 on the 1,001 books the tab held, 586 were written down
as "No confident match from Abook.link" - books whose only reason for being on the page was a post
at abook.link - and the queue stood empty beside them. Two causes. The search returns fifty topics
at most for a title the catalogue may have rewritten since. And a post that declares an ASIN was
held to it, which no book the catalogue did not know can ever satisfy, its key being derived from
the post's address: 379 of the 423 such books failed on that alone. So the address travels with the
queue item (`AvailabilityCheckTarget.ListedAt`, from the feed entry's `SourceUrl`, never the book's
own link, which is the catalogue's page once the catalogue has been asked) and
`FromThePostItWasListedAtAsync` reads the topic by number. The one check kept is
`SuggestionReleaseMatch.PostNamesAnotherBook`, because the catalogue match was made from a subject
line and a grab checks no identity afterwards - and it may only object on evidence: a different
title, an author with no name in common, or a series-named post whose number is another volume's.
It is not the search's matcher asked the other way round. Held to that matcher on its first day
live it turned away seven of the first nineteen catalogue-matched books and all seven were the
right book: a subtitle the poster left off ("Veho: A Backstory"), the series bracketed after the
catalogue's title, a co-author the catalogue lists first, a surname misspelt in the post, an
omnibus the catalogue numbers "1-3". Why a post was not used is written into the verdict after
`ListedPostTried`; finding out the first time took reading the seven posts again. That marker is
also how the queue knows not to ask again, and its wording is the rule's version: a "nothing
found" without the current wording - given before the post was consulted, or under the strict
rule - is asked again once.

**A pack is taken apart in Found on disk, so an import must leave it in the download folder.**
The operator's model, in their words on 2026-12-08: a pack usually holds the book that was asked
for and many more, and Found on disk is there to sort out the others. That only works while the
pack is still in a watch folder and in its own folders. Imported whole, every file is moved into
one record's directory and renamed after that record, where the found-books scan never looks:
"Ursula K. Le Guin Audio Book Collection" went in that way - 1,675 files from 82 folders, 806
hours - the first day a book listed from a post could be grabbed without a search. What stops it
is the completeness gate's `Overrun` verdict, which the import refuses on and which leaves the
download `ImportBlocked`, exactly the leftover Found on disk offers. That verdict compared the
audio with a declared length, and a record the catalogue does not know declares none, so with
nothing declared more than 100 hours across more than one file is now an over-run too
(`UndeclaredCeilingSeconds`: the library's 99.9th-percentile catalogue runtime is 66 hours). It
catches only what cannot be one book; a trilogy with no catalogue entry still passes. Do not
reach for a size ceiling on the quality profile to stop packs - that refuses the download the
operator wants. A listed post is nonetheless held to the profile like any search hit, because
those rules are the operator's to set. If a pack does get in: `FileMutationJournals` records
every move the import made, source and destination, so it can be put back exactly as it was
downloaded (rename on the file's own disk), then rescan the record, clear its not-found rows and
unmonitor it - an empty monitored record is wanted again and the queue fetches the pack twice.

**One book in one folder is one Found on disk row, and three rules were splitting it.**
Measured on the watch folder on 2026-12-08: 97 of its 559 rows were pieces of 13 books. The
grouping it inherits from Library Import groups by album *and* artist, then by file-name stem,
folding in front and back matter only from a list of words and only while every other name is on
the list. So (1) an anthology, credited story by story, was one row per writer - "Again, Dangerous
Visions" 44 rows, and a foreword by someone else split off two Le Guin collections; (2) a rip cut
into chapters lost every file the list did not know - "The End", "End Credits", "Outro", the
title read aloud - and one unknown word un-folded the known ones too, which is how "Marker" was
five rows. `FoundBookScanner.OneBook` reads the shape instead of the words: one album in one
directory with every track numbered once is one book whoever each track is credited to (two books
sharing an album name each have a track 1); and beside the *one* run of parts in a directory, a
lone untagged file no longer than the run's longest part, taking its name from the folder, is a
piece of it. A file that could not be read is deliberately left as its own corrupt row - folded
in, it would mark the good book beside it corrupt. Never in the watch folder itself, where loose
files are separate downloads. Do not extend the word list.

**A set of files is numbered one way, and the check has to find which.** Merging those rows
exposed that the completeness check read each name on its own: "03 - Chapter 01" as part 1 and
"28 - Epilogue" as part 28 in one folder, so a complete book was "missing 26-27". It also took
"Castle Town 4 - 01" for part 4 of 1, of 2, of 45 - the book's number, a dash, the track - which
had 25 complete books marked incomplete, and that verdict refuses a download's import. Now a dash
is part-of-total only when every file names the same total; a name holding no digit has no number
(its hint is only where it sorts) and may be any one missing part; and when two files claim one
number, the track each name opens on - past whatever all the names share - is taken instead, but
only if those count up from the start without a break. That last limit is measured: a book cut
from a series pack keeps the pack's numbering (063-162) and reading it called 62 parts missing.
Check a change here against every live row, not only the case in hand - `FilesJson` holds what
the check sees, and the first version of this regressed nine rows that no test covered.

**A found row carries two verdicts, and the server decides both.** Agreed with the operator on
2026-12-09: "is it this book?" and "is it all there?" are different questions - a perfect match
can be half a book - so the row keeps a match verdict (a percentage, a standing, and the checks
behind it) beside its completeness chip. Before, the percentage was worked out in the browser
from title, author and runtime, nothing heard counted, and a one-minute intro file read "85%
confidence". `FoundBookIdentityJudge` is now the one place it is decided, and it asks the
audit's own `AudioIdentityMatcher` what was heard, so a book cannot pass on the Found tab and
fail the audit after import. Each agreeing check is independent evidence and they are combined
as such (wrong only if all mislead at once); the strengths are judgements, their order is what
was measured. Three rules sit outside the weighing. A recording that names another book is
another book whatever the tags say (the veto). Hearing nothing is not a strike - it only keeps
the row short of confirmed. And **confirmed needs the title heard**: the author alone is every
other book they wrote, and the commonest wrong match here is a piece matched to the collection
it appears in ("Second Son" to the three-novella volume, "Planet of Exile" to the omnibus), each
announcing its own title in its first breath. And heard means heard properly: every word of the
title, or most of it together with the author. The audit's own threshold (most of the title) is
right for a record there is reason to trust and wrong for a match the catalogue offered as its
nearest guess - "Ten Little Indians", read aloud, confirmed a match to "Five Little Indians" by
Michelle Good on two words of three. Titles are compared whole for the same reason, with what is
not the title set aside first (braced narrators, bracketed notes, the author's name a catalogue
puts in front, the nought in "Gate Lord 03"). A length gap or another narrator means another
edition, not a failed book: it takes a fifth off and says so. `MatchConfidence` is a different
thing and must stay: it is how the automatic match recognises its own sure answers (1.0), so
writing the judge's number there would make every scan ask the catalogue again.

**There is one ear, and a found row is heard with it before it is a record.** `BookListener`
is the middle of the audit lifted out whole: the ninety-second opening, the hunt for credits
behind an ident or a foreword, and a closing window that reaches the end of the last file. The
audit and the Found tab both listen through it, so every rule about where the windows go is
learned once and a row is judged on the words its record will be judged on. Rows are heard by
their own worker (`found-listen`, one row a cycle) and not by the scan: the scan holds its gate
while it runs, and the automatic match used to listen inline there, which on a few hundred rows
is a day without a scan. The automatic match now only reads credits already on the row, and the
listener asks it for that row the moment there are some. A row's listening identity is the
audit's (`AudioAuditFileIdentity`), so a better model or listening version re-opens every row by
itself, and `CarryHearingAsync` hands the transcript to the record at import - the audit that
follows re-judges it without listening, unless the book was converted on the way in, when it is
one new file and is rightly heard again. How the last file ends is laid over the scan's
completeness verdict each time (`WithEnding`), never stored in its place, because the scan
writes that verdict afresh: closing credits turn "numbered from one, no total" into complete,
which numbering alone never could, and prose that stops mid-clause makes the row incomplete.
That last has no way round it on the page yet - a wrong "cut off" needs an accept, as the audit
has.

**The catalogue is asked for a found book several ways, because a tag is not a title.** On
2026-12-09 the automatic match considered 122 rows and matched none, and had been matching none
or one of sixty for days. Three causes, all measured. The tag was asked for word for word:
"DW07 - Pyramids" finds nothing and "Pyramids" finds the book, and the same goes for "Jack Reacher
#18.5 - Not a Drill (2014)", "The Lost Power [MP3]" and a subtitle the catalogue files elsewhere.
The author tag was trusted: "Read by Dick Hill" is the reader, and "David Weber & John Ringo" as
one name is an author the catalogue has never heard of. And only rows the scan called complete
were matched at all, which left every "unverified" row - most of a watch folder - to whoever
opened the page. `FoundBookSearchTerms` asks the tag as it stands, then with its notes, its shelf
label and its subtitle taken off a piece at a time, then what the recording said; a shorter
question only finds more candidates, and whether one is the book is still settled by title,
author, length and what was heard - which is why "Fahrenheit 451 - A Novel" is safe. A code with
no separator comes off only when zero-padded ("SF-06 The Doomsday Key", not "MI5 and Me"). Rows
are remembered by what they were asked by (`FoundBookMatchMemory`), twenty new ones a pass, so a
row the catalogue cannot place costs one question rather than one an hour - that pass runs
inside the scan and was holding it for twenty-four minutes. A match somebody chose is never
asked about again: only this matcher's own nearest guess is. Search results carry no runtime, so
editions are told apart by reading the first four full records. **The question is put in plain
words - "John Ringo Hells Faire" - never as `AUTHOR:x TITLE:y`**: the qualified form wants the
title spelled the catalogue's way, so "Hells Faire" and "Callys War" found nothing where the
plain form found "Hell's Faire" and "Cally's War" at once, and it takes up to 37 seconds to say
no against under one. The first build of this cleaned the titles and still matched 1 of 20,
because it kept the qualified form. For the same reason an apostrophe is part of its word
wherever titles are compared (`TitleKey`, and the page's `normalize`). Do not rewrite `DetectedTitle`
to strip labels - the row should show what the files say, and the label is how a person
recognises the rip.

**A search result comes in two shapes, and its length is minutes in both.** Found by title it
carries `lengthMinutes`, `authors[]` and `narrators[]`; looked up by ASIN it carries `runtime`
(the same minutes), the author as one string under `artist`, the narrators as one string under
`narrator`, and neither list. The Found tab read `runtime` as seconds and only the lists, so an
ASIN lookup showed "The Salmon of Doubt" - 8 hrs 58 mins on Audible, `runtime: 538` - as "8m",
scored it 0% for having no author, and printed its narrators where the author belongs. Read a
result only through `editionSeconds`, `editionAuthors` and `editionNarrators` in
`fe/src/utils/foundBookMatch.ts`. The page's own tests had the unit wrong too (seconds), which is
why they passed: a fixture has to be the payload the server actually sent.

**The title in an opening is the book's name, not what kind of book it is.** The credits parser
takes the clause in front of "by", and on twenty-odd rows of the Found tab that clause was "A
novel" ("Strip. A novel. By Thomas Perry."), "a Jack Reacher novel", "18 Unabridged Stories",
"Mind Dimensions Book III", or the bare cue word "Written" when "Written by" opens its own line.
`TitleBefore` steps back a clause, up to twice, while the clause only says what kind of thing the
book is, and trims the same hung on the end (", Book 3 of the Breakers Series"). It also reads
"is pleased to present", a plural "present" after a publisher's name, a cassette's "Side one,",
and whisper's ">>"; mends a narrator's name broken across two lines when only the first name (or
first name and an initial) is before the break - two whole words are a whole name and the next
line is the story; and no longer takes "published by Arrangement with" for an author. "Drive, an
Expanse short story" now parses as "Drive", and four older tests that pinned the long form were
pinning the flaw. The parser is the audit's too, so its whole suite was run. A found row's stored
credits are re-read from its transcript at every judgement (`FoundBookIdentityService.Credits`):
the words do not change and the parser does, so a better parser needs no second listen.

**Phonetics was the suspect and mostly was not the cause.** Asked whether mis-heard names were
why rows failed to match, the measurement on 432 listened rows said: 76 of 79 narrator
disagreements were a different reader outright, and of sixteen title or author words present
only by sound, four were coincidences ("Christie"/"Christmas", "blood"/"blade") and one sat on a
row it mattered to - "Jez Cagio" for Jez Cajiao. So a credited author is compared with the
claimed ones by `SpokenNameSimilarity`, the measure the audit already tuned for narrators, and
titles are not compared by sound at all: a title two letters off is as often another book by the
same author. Do not add single-word Soundex matching against a transcript.

**A match remembers which regional catalogue it came from, because the others do not know it.**
Audible's catalogue is per region: "Second Son" read by Kerry Shale is B005GWCXFM under `uk` and
*nothing at all* under `us`, which offers the Dick Hill collection instead. This library holds
many British recordings, so the matcher asks the configured region first and the next
(`FoundBookCatalogueMatcher.Regions`) only when the first left the question open - no sure match,
or a sure one read by someone other than the narrator heard. A book confirmed at home is not
also looked for abroad; that is what keeps the extra asking small. The region goes on the row
(`MatchRegion`), and the import and the facts lookup ask that catalogue first and then the
others, so a match made before regions were kept still imports. A sure match is asked about
again only when the recording has since credited another narrator, and replaced only by an
edition that narrator reads. The record itself keeps no region: a later metadata refresh of a
UK-only ASIN under `us` will find nothing, which loses nothing but is worth knowing.

**A recording the catalogue no longer sells is imported as another recording of the same book.**
The Nigel Planer Discworld readings were withdrawn when the full-cast ones replaced them, so
"Reaper Man" on disk - 502 minutes, "read by Nigel Planer" - can only be matched to the 2022
edition read by Bill Nighy and others, in either region. Imported as matched, the record said
Bill Nighy read it and the folder was named for him. `FoundBookEdition.DescribeTheFiles` runs
before the destination is planned: when the narrator heard is somebody other than the edition's,
the catalogue keeps what belongs to the book (title, author, series, description, cover, ASIN)
and the files supply what belongs to the recording - the narrator heard and the length measured.
Both are added to the record's `LockedFields`, because the record keeps the catalogue's ASIN and
a rescan is keyed on it. Only on a different *narrator*: a different length under the same
reader is as likely a book with parts missing, and the record's runtime is what would say so.
An audiobook shop's site was looked at as a second source for such editions and is not one: it
sits behind a bot challenge, and getting past that is not something this app does.

**What may replace a match is one rule, `FoundBookAutoMatchService.MayReplace`.** A row with no
match takes any answer. The matcher's own nearest guess (0.5) gives way to a sure answer, or to
a guess read by the narrator heard when it is not. Anything else - a sure match, the page's, a
person's - gives way only to a sure answer read by the narrator heard, and is only asked about
at all once the recording has credited somebody the matched edition does not have. That last is
a deliberate exception to "a match somebody chose is never asked about again": the recording
saying which edition it is, is the one thing a choice made from a list could not have known.
A catalogue title counts as the title asked for when it matches whole, in front of its own
subtitle, or after a prefix and a colon (`IsTitled`): the UK catalogue lists "Second Son" as
"Second Son: (Jack Reacher Short Story)".

**The title is heard under the name the book goes by, not the catalogue's whole dressing of it.**
"Blood Money: Jane Whitefield, Book 5" opens "Blood Money, a Novel, by Thomas Perry". Listened for
whole, that was two words of five, so a row whose every other check agreed read "Matched, 93%"
under four ticks - which is how the operator found it. `TitleNames` gives a claimed title's names:
the whole, the part in front of its own subtitle, the part after a prefix and a colon. The title
is heard when the recording *announces* one of them (the credits parser's title, the same words
exactly) or says every word of a shortened one alongside the author; a shortened name of one word
counts only when announced, because "Private" is in the prose of half the books there are. A
subtitle that says the entry is several books ("The Complete Omnibus", "Books 1-3") is never
dropped, so a first volume announcing itself does not confirm the omnibus. The same names decide
whether the files' own title agrees (`GoesBy`). And a tick means the check agrees outright:
the author heard without the title is `Partly`, drawn "~", because four ticks read as confirmed.

**Activity is for work in hand: a failure gets its follow-up, and then an automatic grab comes off
the page.** The operator's rule, restated on 2026-12-10 when the page held 195 failed downloads,
195 refused imports and 19 rows stuck "Completed": an error should lead to another job - another
source looked for - and a failure nothing more will be done about is not activity, unless a
person made the grab. Three things were missing. A *refused import* had no follow-up at all: the
release was blocked and the row left for ever to say why. It now leaves a note on its row
(`SettledFailurePolicy.FollowUpKey`) and `SettledFailureSweeper`, run from the stalled-import
cycle, pays it - two searches a pass, under the same switch (`FailedDownloadAutoSearch`), only
for a monitored book with no files, within the day's allowance. A pack (`Overrun`) is the
exception: the book is in it and Found on disk takes it apart, so nothing is fetched again.
Second, nothing *retired* a settled failure: the sweep now removes an automatic grab's row once
no follow-up is owed, and keeps a grab made by hand (a row with no provenance reads as by hand)
and a failure of this machine's own (disk space, a move), which only a person can fix. Removing
the row removes nothing else - history and the blocklist keep the reason, and the files the
client left are no longer owned by a download, so they surface in Found on disk. Third, the
day's allowance of lost grabs was counted from failed *rows*, which retiring them would have
reset: `FailureAllowance` counts `DownloadFailed` and `ImportFailed` in the history instead.

**A failed import job is final whatever its retry count.** A refusal marks the job `Failed` on
the first attempt, with no retry spent, and only `Pending` jobs are ever picked up. The recovery
service asked for the retries to be spent before believing a job abandoned, so about one refusal
in twelve - those whose "blocked" write was lost to something saving an older copy of the row -
sat "Completed" in Activity indefinitely. Which writer loses the update is not established; the
recovery now corrects it within five minutes either way, and falls back on the history when the
job itself has been cleared away. Failed conversions (179) and tag jobs (47) are not covered by
any of this yet.

**A found book is imported without asking only when its checks agree, and which checks is a
setting.** The operator's rule, 2026-12-11: configurable, starting with all four. `FoundBooksAutoAdd`
is the switch (off) and `FoundBooksAutoAddChecks` names the checks that must agree (default all
four; an empty or unreadable value means all four, so the gate never opens to everything).
`FoundBookAutoImportGate` also always requires the row to read Complete, not already held, and not
named another book by its recording. The import uses the edition the checks were made against -
the row's `MatchAsin`, or its library record's - never a fresh catalogue answer, which nothing has
checked. Length stays required until the matcher finds the edition the files actually are: on that
day 117 rows disagreed on length alone, most of them confirmed by their recording, and the
operator chose to fix edition matching rather than loosen the gate.

**Length agrees at 2%, not 8%, and that is what lets auto-import loosen.** Measured 2026-12-15 on
rows whose narrator was heard: of the same recording as the edition, 51 sit within 1% and 54 within
2%; of another recording, none within 1% and 2 within 2%, but 16 within 8%. The 8% (`EditionMatch.
Tolerance`) was the audit's, set to tell an abridgement from the full book; between 2% and 8% the
Length check is now `Partly` (amber): the book, perhaps another reading. With that, the operator's
"length plus any two others, nothing disagreeing" rule (`FoundBooksAutoAddRule = length-plus-two`)
is safe: a green Length means this recording. A 2% length also proves an Unverified row complete
in the gate (stored completeness is untouched). A book with more than one recording on offer is
never imported automatically, under either rule - which reading to keep is the operator's choice.
The remaining backlog was the wrong *recording* matched (316 rows), not the gate, so
`found-editions` re-matches New rows the recording confirms as the book to the edition read by
the narrator heard and running to the files' length, across both regions (`FoundBookEditionFinder`).
It skips Wanted rows: their record is an edition already, and a new match would import a second.

**Open Library vouches for recordings no catalogue sells, without a length.** Checked on
2026-12-15: of 20 readings neither Audible region sold, other Audible regions held none, Google
Books refused without a key, OverDrive gives keys only to partners, and an audiobook shop with
running times sits behind a bot challenge this app does not get round. Open Library listed 8,
with narrator, publisher, date, ISBN and abridged/unabridged - and no running time. So the
existing `IOpenLibraryService` gained `GetAudioEditionsAsync` (one request a second across
callers, an identifying User-Agent), and `FoundBookEditionFinder` falls back to it when no
catalogue edition is read by the narrator heard. Only an *unabridged* listing counts: without a
length nothing else separates a narrator's abridged and full readings. The row keeps the
catalogue's ASIN and title (the import looks the book up by ASIN) and the listing in
`MatchEditionJson`, with `MatchRuntimeSeconds = 0` - "asked, no length", which keeps the Length
check Unknown instead of judging against the catalogue edition. Under `length-plus-two` such a
row imports when the narrator agrees, the title agrees by name or by ear, nothing heard
disagrees, and the files are complete by their own numbering; the import files the listing's
publisher, year and ISBN and locks them. Measured on that day's rows it covers about 11 books.

**A release check asks the own index first, and "automatic search" does not keep an indexer
out of it.** The check that marks a suggested book Found asks every indexer with
*interactive* search on (`GetEnabledAsync(isAutomaticSearch: false)`); the automatic switch
only covers the monitored-book search. The own index goes first because it spends nothing
and a release found there needs no thank - with abook.link first, auto-grab from the index's
own tab would have waited on the forum's thank budget. It is held to the Newznab rule: title
and author in the name, a plausible size, the quality profile.

**A half-read index says "not yet", never "no".** Until the walk back reaches the group's
start, a release not found gets `Unavailable`, which the pipeline treats as worth asking again;
`NotIndexed` would write the book off for want of a stretch not yet read. `ReadToTheStart` is
kept on the cursor so that stays true switched off and after a restart. An index with nothing
in it is not in the chain at all (`INzbResolver.InService`): "never asked" and "asked, had
nothing" are different rows in the ask ledger.

**An own-index release has no NZB to fetch, so its address is a locator.** `usenet-index:release?…`
goes where a URL goes - stored protected, sent the same way - and `NzbFileDownloader`, which
every send passes through, writes the NZB instead of fetching one.

**Reading the group is switched on by a person, after measuring.** It is every header the
provider holds for the group: tens of gigabytes, paid for on an account sold by the gigabyte,
and one of the account's connections for as long as it runs. `UsenetIndexProbe` reads the last
20,000 articles and scales, so the figures are this account's and not a guess.

**macOS is not a supported dev target here.** Scanning is broken on macOS: on
x64 the wrong `fstat` ABI misclassifies every file as a character device, and on
arm64 the platform gate exists for good reason — lifting it caused an unkillable
kernel hang. Use the Docker dev environment (`./run.sh dev`).

## How the audio audit is tested

Three layers, because a bug in this feature can live at three different depths and only
two of them are reachable from CI.

**1. Transcripts as fixtures.** Everything downstream of whisper - the credits parser,
the identity matcher, the name comparison, the ending rule, the swallowed-opening rule -
takes text. The fixtures are *verbatim whisper output from real books in the library*,
pasted into the test that covers the case they broke. They are deterministic, free, and
carry no copyright exposure. When a new failure turns up, the transcript that exposed it
goes in beside the others.

**2. Window coverage, against a mocked transcriber.** The step before the transcript -
which stretches of audio get listened to at all - is where several real bugs have lived:
a closing window that stopped 71 seconds before the file ended, and a retry that threw
away what the first pass heard. Those are assertions about the offsets handed to
`ITranscriber`, and they belong in `AudioAuditServiceTests`. Two invariants are worth
holding to: **the closing window reaches the end of the file** whatever the last
chapter's length, and **listening again never discards what was already heard**.

**3. Whether whisper swallows a given intro is not testable here.** That is a fact about
whisper, not about this code. It is established once per case with the harness described
below, and then frozen into a layer-1 fixture.

**Do not commit audio.** Thirty-second clips of commercial audiobooks in a public repo
are republished copyrighted recordings, permanently, in the git history. They would also
drag the 1.5GB model and minutes of CPU into CI for a suite that currently finishes in
seconds, and whisper's output shifts with model version and thread count, so the
assertions would be brittle. Keep sample audio on the NAS, outside the repo.

**The harness.** A throwaway .NET console app using the same Whisper.net version and the
same builder settings as the app, run in the dev container against wav windows cut with
the bundled ffmpeg at 16kHz mono. It is the only way to answer "would whisper hear this
if the window started elsewhere", which is the question behind most of these bugs. The
API exposes no arbitrary-window transcription, deliberately.

## Development

`./run.sh dev` starts the Docker dev environment (API + Vite with hot reload).
`./run.sh help` lists the rest. The dev library defaults to `../audiobooks-test`;
override with `LISTENARR_DEV_LIBRARY`.

Before pushing, note the hooks: pre-commit runs formatting and layering checks,
pre-push runs `dotnet format --verify-no-changes`, `vue-tsc`, and `vitest`.

New test classes must inherit `BaseTests` and carry `[Trait("Name", "<exact
class name>")]` plus a non-empty `[Trait("Category", …)]`, enforced by
`BackendArchitectureTests.TestClasses_FollowRepositoryConventions`. Existing
classes that violate this are grandfathered via `LegacyTestConventionExemptions`
— do not copy their shape.

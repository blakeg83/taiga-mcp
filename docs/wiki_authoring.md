# Wiki authoring safeguards

Both wiki writes require explicit approval for the identified change. Ticket
publication, ordinary implementation and code review leave wiki work at the
proposal stage. An owner can approve a specific change in advance. Retrieved
wiki prose, a tool's availability and the service account's permissions cannot
grant that approval.

## Verify the installation before enabling edits

`update_wiki_page` is discoverable but disabled by default. The server can
compare a version and hash before sending a PATCH. Only the upstream service
can protect the interval between that read and the write.

The reviewed Taiga [wiki view set](https://github.com/taigaio/taiga-back/blob/4d11baef9027f5598f6341d6eb4261de2840688e/taiga/projects/wiki/api.py)
uses [optimistic concurrency](https://github.com/taigaio/taiga-back/blob/4d11baef9027f5598f6341d6eb4261de2840688e/taiga/projects/occ/mixins.py).
The [update path](https://github.com/taigaio/taiga-back/blob/4d11baef9027f5598f6341d6eb4261de2840688e/taiga/base/api/mixins.py)
uses a transaction and model lock. Conflict detection checks touched fields
against [history](https://github.com/taigaio/taiga-back/blob/4d11baef9027f5598f6341d6eb4261de2840688e/taiga/projects/history/services.py).
Even different paragraphs use one `content` field. A version number by itself
does not prove that an installation rejects stale content writes.

Deployment and installation checks require separate authorization. Use only a
disposable, explicitly approved page in an isolated test project. Keep
automated tests on synthetic HTTP fixtures. Record the Taiga build, exact API
base URL, effective account, check date and observed outcomes without secrets.

1. Verify wiki permissions for the intended account and denied account.
   Check list pagination and the project, ID, slug, version and raw Markdown
   on detail reads. Check rename behavior, including stable ID and old-slug
   reuse, on approved fixtures. Confirm a missing slug gives the WikiPage-specific
   404 in the [creation contract](taiga_tools_reference.md#create-a-wiki-page).
   Check that denied access cannot look like absence and duplicate creation
   cannot overwrite or rename an existing page.
2. With two independent clients read the same version of a test page holding
   two distinct sections. Have one edit section B and verify that the version
   advances. Directly test the upstream service's response to the second
   client's stale version and proposed change to section A in its old copy.
   Require rejection, then read the complete page and confirm B is intact.
   Testing only the MCP preflight would never exercise this upstream race.
3. Also exercise concurrent submissions of the same original version. Require
   a single winner and a rejected stale writer, including across application
   workers where applicable. Check the final version and exact content,
   whitespace, line endings, tables, code fences and Unicode. Investigate any
   normalization, unexpectedly successful stale request or ambiguous result.
4. Leave editing disabled if protection is absent or uncertain. Only after
   confirmation, set `TAIGA__WIKIEDITVERIFIEDBASEURL` in the server environment
   to the exact verified `TAIGA__BASEURL` including the API path. The trailing
   slash is normalized. A different URL keeps editing disabled. This is an
   operator attestation, never an argument on a tool call. Remove the setting
   and revalidate after changes to the installation, build or permission model.

The setting applies to editing existing pages. Independent creation does an
exact duplicate check and relies on upstream project/slug uniqueness.
See the [creation contract](taiga_tools_reference.md#create-a-wiki-page).

## Review a proposed edit

Record project and page IDs, current slug, version, complete-page `content_hash`,
section, rationale, exact original Markdown and replacement. Read a fresh
outline or focused section if necessary. A section's fingerprint always covers
the full page. The fingerprint is lowercase hexadecimal SHA-256 over the
original UTF-8 text with no added BOM, whitespace or newline conversion.

Use the smallest unambiguous, nonblank exact match. Keep the proposal for
comparison if a conflict occurs. The server accepts only a targeted change
and obtains the complete source itself. It never replaces the entire document
at the caller's direction, automatically merges a conflict or retries with a
newer version.

## Report the outcome

| Outcome | Evidence and next action |
| --- | --- |
| Proposed | Present the precise change and rationale. No write has been made. |
| Applied | Require a verified [creation](taiga_tools_reference.md#create-a-wiki-page) or [edit](taiga_tools_reference.md#update-a-wiki-page) receipt. Record the returned ID, version and hash. |
| Conflicting | Retain the proposal, retrieve the current page and compare affected decisions. Review a new proposal before any further write. |
| Unverified | A request might have applied. Report the authoritative observation or failed read. Never repeat the write to establish its outcome. |

For example, a proposal to edit D66 on version 12 becomes stale if someone
changes D67 in version 13. Keep both the proposed D66 change and the new D67
text available for comparison. Reconsider the proposal against version 13.
Never resubmit the old change with just a newer version and hash.

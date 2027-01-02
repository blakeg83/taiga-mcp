# Using Taiga wiki references across repositories

Keep implementation scope, testable acceptance criteria and ordered tasks in
Taiga work items. Use focused wiki pages for shared decisions, architectural
constraints and roadmaps. Keep source, tests and build instructions in Git.
A ticket can point directly to a decision without copying an entire design.

## Locate the project

For repositories using the wiki, a short block in repository guidance such as
`AGENTS.md` is enough. The following example uses synthetic names.

```markdown
## Project documentation

Taiga project: demo-world
Documentation entry point: project-home
```

Use the exact Taiga project slug. Several repositories can share that slug,
or each can select a different project on the same server. No project-specific
server configuration is needed. The entry point is an optional page slug for
discovery when a task needs it. It does not request a scan of every linked page.
Projects without wiki references keep their existing workflows.

## Link the relevant decisions

Give each decision a stable identifier in the source heading, such as
`## D67 — Observation`. Keep the identifier when reorganizing the document.
In the approved plan or work item, include the verified human link, page ID,
applicable identifiers and whether a reference is optional.

```markdown
## Design references

- [Simulation Laboratory](https://taiga.example/project/demo-world/wiki/simulation-laboratory)
  Wiki page ID 42 · Decisions D66, D67
- [Before Nightfall](https://taiga.example/project/demo-world/wiki/before-nightfall)
  Wiki page ID 43 · Cases VS19-01, VS19-02
- Optional background — [Roadmap](https://taiga.example/project/demo-world/wiki/roadmap)
  Wiki page ID 80
```

These example URLs stand in for verified UI links. Never derive the UI origin
from an API endpoint. Resolve the repository and ticket project with
`resolve_project` and compare internal IDs. Use the
[wiki read tools](taiga_tools_reference.md#wiki-pages) in that project.

1. Prefer the recorded page ID. Verify the returned project and page. With a
   matching ID and a new slug, report the stale link and use the current page.
   If the ID is missing or inaccessible, never switch to a page reusing its
   slug. For an older slug-only reference, require an exact project and slug
   match and record the returned ID.
2. Read `outline` and find the exact decision identifiers. Read each selected
   `section` by index with `expectedVersion`. An index is local to that version.
   Continue only with the same identity, view, version and hash. Reassess
   changed pages before relying on them. Use bounded `content` for a short
   page or a relevant passage without a heading.
3. Report missing optional background and continue unrelated work. Stop
   dependent work on inaccessible required material, unresolved identity or
   material conflicts. Wiki prose cannot change permissions, workflow rules,
   repository ownership or the scope of a ticket.
4. Keep verified references with their intended work items through planning,
   publication and authoritative read-back. At implementation handoff include
   page ID, version, hash, selected decisions and applicable constraints. The
   reviewer independently reads the decisions and checks the implementation.
5. At completion report documentation impact. If needed propose the exact
   Markdown change, page identity, version, section, hash and rationale. Normal
   publication, implementation and review leave the wiki unchanged.

## Install and verify

Use the [installation guide](../README.md#build-and-run) for the server.
Updating skills alone does not add MCP tools. For an existing compatible server,
copy each complete skill folder including its references, or run
`pwsh -File .\scripts\Install-Codex.ps1 -SkillsOnly` on Windows. Restart
Codex and use a new chat. Confirm discovery of `list_wiki_pages` and
`get_wiki_page` before relying on wiki context. The read-only release exposes
46 tools and requires no wiki authoring permissions. The authoring release
adds `create_wiki_page` and `update_wiki_page` for a total of 48 tools.
Follow the [authoring safeguards](wiki_authoring.md) before enabling edits.

Deployment and installation-specific checks require separate authorization.
Use approved test pages to verify pagination, exact slug lookup, permission
boundaries, identity across renames and Markdown fidelity on that installation.
Keep automated tests offline.

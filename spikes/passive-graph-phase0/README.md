# Passive Graph API: Phase 0 prototype

This is the throwaway prototype I used for the Phase 0 checks in the Passive Graph API RFC (PR #46). It rebuilds the
same overlay from your own client, so no game files are shared here.

It adds two nodes:

| | Character tree | Atlas tree |
|---|---|---|
| Graph id | 30000 (unused by every 3.29.3d `.psg` and `PassiveSkills`) | 30001 |
| `PassiveSkills` row | `lece_test_char` "LECE Test Node", clone of `spell_damage721` (Spell Damage and Mana) | `atlas_lece_test` "LECE Test Atlas Node", clone of `atlas_path_8` (Map Drop Chance) |
| Anchor (one edge) | 57264, next to the Witch start | 42692, next to the Atlas root 29045 |
| New group position | (-301.555, -3244.8467), orbit 0 | (-553.385, -507.2559), orbit 0 |

This is not the RFC design. It uses fixed ids, a raw replacement `.psg` and no ledger. It's here only so we can
hand-test the same artifact.

## What the branch changes

The prototype appends rows to `PassiveSkills` through `DatPatchMerger`. For that, this branch adds the `PassiveSkills`
table to `data/schemas/poe-3.29-dat-schema.json` and to `Dat64SchemaRegistry.AppendableRegistryTables`. The mirrors
and tests of that set aren't updated, and the change isn't meant for a PR.

## Build the overlay

You need a 3.29.3d client and a LocalExile server checkout. The `.psg` codec, `src/GameServer.Data/PassiveSkillGraph.cs`,
is compiled from that checkout rather than copied here.

```
dotnet build spikes/passive-graph-phase0 -c Release -p:LocalExileRoot=<LocalExile checkout>
dotnet run --project spikes/passive-graph-phase0 -c Release --no-build -- <client dir> <out dir> [<LocalExile>/Tools/ooz/ooz_worker.mjs]
```

- The program only reads the client archive.
- It writes `<out dir>/files/Data/PassiveSkills.datc64`, `files/Metadata/PassiveSkillGraph.psg` and
  `files/Metadata/AtlasSkillGraphs/AtlasSkillGraph.psg`.
- The ooz worker is the fallback decoder I passed; it needs node.
- `--roundtrip` in place of `<out dir>` prints the codec round-trip check for every stock `.psg`.

The expected SHA-256 values below are what I got on 3.29.3d. The program prints "matches Phase 0" when yours are the
same.

| File | Input (stock) | Output |
|---|---|---|
| Data/PassiveSkills.datc64 | 83763D4491F00D85500B6B998DD086472550650738D7A3F16353B5E3D4474020 | 90E1959E8B7EEB4D99FDC33BBA0ED665BED99F380CE72941B21A22EBB3F29580 (2,766,742 bytes) |
| Metadata/PassiveSkillGraph.psg | 82D82CD3CD2DAD81606AF0DA9D18FCD53B2E92CF006550947D65A4F7E102DC32 | DF41F2D7BE43DEC967E8D267EE4235EFEFF27D2919CAA45932B2BF93E6E84856 (78,116 bytes) |
| Metadata/AtlasSkillGraphs/AtlasSkillGraph.psg | CF58DDD58781A613DB064BC8F17BABB56AEACFD2C3ED303B35FAD80A19F8DA88 | BD589CF02574085A9A4BFB5C0745D9AE1DE973055358DEDD6D3C39D98FB14A8F (26,255 bytes) |

## Install and test

1. **Client.** Copy `<out dir>/files` to `<Client>/Mods/passive-graph-phase0/files`. LECE serves it as a loose
   overlay from the first read. `NATIVEMODS_TRACE_FILES=1` logs the `[OVERLAY] Served …` lines in
   `nativemods-shim.log`.
2. **Server.** On a copy of a LocalExile checkout (main d8334e79d, 3.29.3c data), run:

   ```
   sqlite3 data/client.db < spikes/passive-graph-phase0/inject.sql
   ```

   It clones the two rows and adds the nodes, edges and groups to `passive_graph_nodes`, `passive_graph_groups` and
   `passive_graph_group_nodes` (graph 0 = normal, graph 2 = Atlas). Run it only once.
   - In my Phase 0 runs I used the positions rounded to whole units; this SQL uses the exact values. The server only
     uses positions for jewel radii.
3. **Character test.** Use any character whose tree reaches the Witch start, for example a level 20 Witch. Allocate
   57264, then 30000.
   - The Gateway logs `passives allocate [30000 LECE Test Node]`, and the mana goes up from the cloned stats.
4. **Atlas test.** With the Atlas unlocked, allocate 42692, then 30001. In my test the patched client showed one point
   fewer left than a stock client given the same server state, which suggests the stock client ignores 30001.
5. **Uninstall.** A character that holds 30000 can't log in once the rows are gone. This is the server's current
   "unknown node in save" behaviour, so use a throwaway character. Atlas nodes are dropped silently.

What I couldn't check: whether the nodes are drawn and can be hovered. Robot screenshots never render the tree canvas.

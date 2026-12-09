-- Phase 0 prototype: add the two test nodes to a LocalExile server's data/client.db (3.29.3c data, main d8334e79d).
-- Run once on a COPY of the server checkout: sqlite3 data/client.db < inject.sql
-- graph 0 = normal tree (metadata/passiveskillgraph.psg), graph 2 = Atlas (metadata/atlasskillgraphs/atlasskillgraph.psg).
BEGIN;

-- PassiveSkills rows: clones of spell_damage721 and atlas_path_8 with a new Id, Name and PassiveSkillGraphId.
CREATE TEMP TABLE clone AS SELECT * FROM PassiveSkills WHERE Id IN ('spell_damage721', 'atlas_path_8');
UPDATE clone SET _row = (SELECT max(_row) + 1 FROM PassiveSkills), Id = 'lece_test_char', Name = 'LECE Test Node', PassiveSkillGraphId = 30000 WHERE Id = 'spell_damage721';
UPDATE clone SET _row = (SELECT max(_row) + 2 FROM PassiveSkills), Id = 'atlas_lece_test', Name = 'LECE Test Atlas Node', PassiveSkillGraphId = 30001 WHERE Id = 'atlas_path_8';
INSERT INTO PassiveSkills SELECT * FROM clone;
DROP TABLE clone;

-- Graph topology: the new node and its edge to the anchor (adjacency is stored on both ends).
UPDATE passive_graph_nodes SET adjacent = (SELECT json_group_array(v) FROM (SELECT value AS v FROM json_each(adjacent) UNION SELECT 30000 ORDER BY v)) WHERE graph = 0 AND id = 57264;
UPDATE passive_graph_nodes SET adjacent = (SELECT json_group_array(v) FROM (SELECT value AS v FROM json_each(adjacent) UNION SELECT 30001 ORDER BY v)) WHERE graph = 2 AND id = 42692;
INSERT INTO passive_graph_nodes VALUES ((SELECT max(_row) + 1 FROM passive_graph_nodes), 0, (SELECT max(ord) + 1 FROM passive_graph_nodes WHERE graph = 0), 30000, '[57264]');
INSERT INTO passive_graph_nodes VALUES ((SELECT max(_row) + 1 FROM passive_graph_nodes), 2, (SELECT max(ord) + 1 FROM passive_graph_nodes WHERE graph = 2), 30001, '[42692]');

-- Positions (jewel radii only): one new group per node, the node on orbit 0. Same floats as in the patched .psg.
INSERT INTO passive_graph_groups VALUES ((SELECT max(_row) + 1 FROM passive_graph_groups), 0, (SELECT max(ord) + 1 FROM passive_graph_groups WHERE graph = 0), -301.555, -3244.8467);
INSERT INTO passive_graph_group_nodes VALUES ((SELECT max(_row) + 1 FROM passive_graph_group_nodes), (SELECT max(_row) FROM passive_graph_groups), 0, 30000, 0, 0);
INSERT INTO passive_graph_groups VALUES ((SELECT max(_row) + 1 FROM passive_graph_groups), 2, (SELECT max(ord) + 1 FROM passive_graph_groups WHERE graph = 2), -553.385, -507.2559);
INSERT INTO passive_graph_group_nodes VALUES ((SELECT max(_row) + 1 FROM passive_graph_group_nodes), (SELECT max(_row) FROM passive_graph_groups), 0, 30001, 0, 0);

COMMIT;

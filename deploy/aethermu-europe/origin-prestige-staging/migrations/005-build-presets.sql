BEGIN;
CREATE SCHEMA IF NOT EXISTS aether_build;
CREATE TABLE IF NOT EXISTS aether_build.presets (
    character_id uuid NOT NULL,
    realm text NOT NULL,
    slot integer NOT NULL CHECK (slot BETWEEN 1 AND 3),
    class_number integer NOT NULL,
    targets integer[] NOT NULL CHECK (cardinality(targets) = 5 AND array_position(targets, NULL) IS NULL),
    PRIMARY KEY (character_id, realm, slot)
);
ALTER TABLE aether_build.presets ADD COLUMN IF NOT EXISTS name text NOT NULL DEFAULT '';
COMMIT;

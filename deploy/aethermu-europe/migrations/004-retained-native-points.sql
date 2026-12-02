-- Owner-approved T03 correction: retain earned native attribute points separately from APP.
-- Apply only to the explicitly selected isolated database, before deploying the matching runtime.
BEGIN;
DO $$ BEGIN
  IF current_database() NOT LIKE 'aether_playable_ascension_%'
     AND current_database() NOT LIKE 'aether_prestige_test_%'
     AND current_database() NOT LIKE 'aether_gr_test_%' THEN
    RAISE EXCEPTION 'Retained points migration requires an isolated test database';
  END IF;
END $$;
ALTER TABLE aether_prestige.characters
  ADD COLUMN IF NOT EXISTS retained_stat_points integer NOT NULL DEFAULT 0
  CHECK (retained_stat_points >= 0);
COMMIT;

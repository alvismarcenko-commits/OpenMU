"""Exercise the Guild Treasury schema with a fresh, network-disabled PostgreSQL container."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import subprocess
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
SCHEMA = ROOT / "src/AetherMarketplaceGameServer"
TREASURY = "00000000-0000-0000-0000-000000000001"
GUILD = "00000000-0000-0000-0000-000000000002"
EVENT = "00000000-0000-0000-0000-000000000003"


def docker(*args, check=True, **kwargs):
    return subprocess.run(["docker", *args], check=check, timeout=180, **kwargs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    out = parser.parse_args().output / f"guild-recovery-{uuid4().hex}"
    out.mkdir(parents=True)
    container = docker("run", "-d", "--pull", "never", "--network", "none",
                       "--label", "aether.task=cc000015-economy-v11",
                       "-e", "POSTGRES_HOST_AUTH_METHOD=trust", "postgres:17.11",
                       capture_output=True, text=True).stdout.strip()

    def pg(command, *args, **kwargs):
        return docker("exec", "-i", container, command, "-U", "postgres", *args, **kwargs)

    def ready():
        deadline = time.monotonic() + 180
        while time.monotonic() < deadline:
            if pg("pg_isready", "-h", "127.0.0.1", check=False, capture_output=True).returncode == 0:
                return
            time.sleep(2)
        raise TimeoutError("Isolated PostgreSQL did not become ready")

    def query(statement, db="treasury_src"):
        return pg("psql", "-XAtq", "-v", "ON_ERROR_STOP=1", "-d", db,
                  "-c", statement, capture_output=True, text=True).stdout.strip()

    snapshot = """
        SELECT jsonb_build_object(
            'realm_wallets',(SELECT jsonb_agg(w ORDER BY realm,account_id) FROM aether_marketplace.ac_wallet w),
            'realm_ledger',(SELECT jsonb_agg(w ORDER BY realm,operation_id) FROM aether_marketplace.ac_wallet_ledger w),
            'guilds',(SELECT jsonb_agg(g ORDER BY realm,guild_id) FROM aether_marketplace.guild_ac_treasury g),
            'awards',(SELECT jsonb_agg(a ORDER BY realm,cycle_id,guild_id) FROM aether_marketplace.guild_ac_ledger a),
            'cycles',(SELECT jsonb_agg(c ORDER BY realm,cycle_id) FROM aether_marketplace.siege_payout_cycle c),
            'recipients',(SELECT jsonb_agg(r ORDER BY realm,cycle_id,place) FROM aether_marketplace.siege_payout_recipient r)
        );
    """

    try:
        ready()
        pg("createdb", "treasury_src")
        for file in ("marketplace-ac-wallet-fix3.sql", "marketplace-siege-payout-staging.sql",
                     "marketplace-siege-history-staging.sql", "marketplace-siege-alpha-c-staging.sql"):
            pg("psql", "-Xq", "-v", "ON_ERROR_STOP=1", "-d", "treasury_src",
               input=(SCHEMA / file).read_bytes())
        suite = pg("psql", "-Xq", "-v", "ON_ERROR_STOP=1", "-d", "treasury_src",
                   input=Path(__file__).with_name("siege-payout-staging.sql").read_bytes(),
                   capture_output=True)
        (out / "payout-test.log").write_bytes(suite.stdout + suite.stderr)

        alpha_suite = pg("psql", "-Xq", "-v", "ON_ERROR_STOP=1", "-d", "treasury_src",
                         input=Path(__file__).with_name("siege-alpha-c-staging.sql").read_bytes(),
                         capture_output=True)
        (out / "alpha-c-test.log").write_bytes(alpha_suite.stdout + alpha_suite.stderr)

        query(f"""
            INSERT INTO aether_marketplace.ac_wallet (realm,account_id,balance)
            SELECT realm,'{TREASURY}',opening FROM (VALUES
                ('Origin',101),('Legacy',200),('Evolution',301),('Ascension',400)) fixture(realm,opening);
            INSERT INTO aether_marketplace.guild_ac_treasury (realm,guild_id)
            SELECT realm,'{GUILD}' FROM aether_marketplace.ac_wallet;
            INSERT INTO aether_marketplace.siege_payout_cycle (realm,cycle_id,evidence,approved_by)
            SELECT realm,'{EVENT}','synthetic-final-result','fixture' FROM aether_marketplace.ac_wallet;
            INSERT INTO aether_marketplace.siege_payout_recipient
            SELECT realm,cycle_id,1,'{GUILD}' FROM aether_marketplace.siege_payout_cycle;
            SELECT aether_marketplace.settle_siege_payout(realm,cycle_id)
            FROM aether_marketplace.siege_payout_cycle ORDER BY realm;
        """)
        before = json.loads(query(snapshot))
        expected = {"Origin": (101, 50), "Legacy": (200, 100), "Evolution": (301, 150), "Ascension": (400, 200)}
        for wallet in before["guilds"]:
            realm = wallet["realm"]
            opening, award = expected[realm]
            assert wallet["balance"] == award
            assert next(a for a in before["awards"] if a["realm"] == realm)["amount"] == award
            assert next(w for w in before["realm_wallets"] if w["realm"] == realm)["balance"] == opening - award
            assert next(a for a in before["realm_ledger"] if a["realm"] == realm)["amount"] == -award

        start = time.monotonic()
        archive = pg("pg_dump", "-Fc", "treasury_src", capture_output=True).stdout
        backup_seconds = time.monotonic() - start
        path = out / "treasury.pgdump"
        path.write_bytes(archive)
        digest = hashlib.sha256(archive).hexdigest()
        assert hashlib.sha256(path.read_bytes()).hexdigest() == digest
        start = time.monotonic()
        pg("createdb", "-T", "template0", "treasury_restore")
        pg("pg_restore", "--single-transaction", "--exit-on-error", "-d", "treasury_restore",
           input=path.read_bytes())
        restore_seconds = time.monotonic() - start

        docker("stop", "--timeout", "90", container, stdout=subprocess.DEVNULL)
        docker("start", container, stdout=subprocess.DEVNULL)
        ready()
        for db in ("treasury_src", "treasury_restore"):
            assert json.loads(query(snapshot, db)) == before
            query(f"SELECT aether_marketplace.settle_siege_payout('Origin','{EVENT}');", db)
            assert json.loads(query(snapshot, db)) == before

            query("""
                DO $test$
                BEGIN
                    BEGIN
                        UPDATE aether_marketplace.siege_payout_cycle SET evidence='changed' WHERE realm='Origin';
                        RAISE EXCEPTION 'Terminal event changed';
                    EXCEPTION WHEN object_not_in_prerequisite_state THEN NULL;
                    END;
                    BEGIN
                        DELETE FROM aether_marketplace.siege_payout_recipient WHERE realm='Origin';
                        RAISE EXCEPTION 'Terminal recipient removed';
                    EXCEPTION WHEN object_not_in_prerequisite_state THEN NULL;
                    END;
                END
                $test$;
            """, db)
            assert json.loads(query(snapshot, db)) == before

        alpha_event, nonce = str(uuid4()), str(uuid4())
        query(f"INSERT INTO aether_marketplace.siege_alpha_binding VALUES ('Origin','{nonce}','isolated-alpha-c');")
        request = f"SELECT aether_marketplace.settle_siege_alpha_c('Origin','{nonce}','{alpha_event}','{GUILD}',false);"
        with ThreadPoolExecutor(max_workers=8) as pool:
            outcomes = list(pool.map(lambda _: query(request), range(8)))
        assert outcomes == ["26"] * 8
        after = json.loads(query(snapshot))
        assert next(g for g in after["guilds"] if g["realm"] == "Origin")["balance"] == 75
        assert sum(a["cycle_id"] == alpha_event for a in after["awards"]) == 1

        # Terminate only a new transaction in this disposable database. This
        # exercises PostgreSQL rollback, independently of GameServer recovery.
        crash_event = str(uuid4())
        crash_request = f"SELECT aether_marketplace.settle_siege_alpha_c('Origin','{nonce}','{crash_event}','{GUILD}',false);"
        app_name = f"guild-crash-{uuid4().hex}"
        with subprocess.Popen(
            ["docker", "exec", "-e", f"PGAPPNAME={app_name}", container,
             "psql", "-XAtq", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", "treasury_src",
             "-c", f"BEGIN; {crash_request} SELECT pg_sleep(60); COMMIT;"],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        ) as process:
            deadline = time.monotonic() + 15
            while time.monotonic() < deadline:
                terminated = query(
                    f"SELECT pg_terminate_backend(pid) FROM pg_stat_activity "
                    f"WHERE application_name='{app_name}' AND wait_event='PgSleep';")
                if terminated == "t":
                    break
                time.sleep(0.25)
            else:
                raise TimeoutError("Fixture transaction never reached its pre-commit checkpoint")
            assert process.wait(timeout=15) != 0

        assert json.loads(query(snapshot)) == after
        assert query(crash_request) == "13"
        recovered = json.loads(query(snapshot))
        assert query(crash_request) == "13"
        assert json.loads(query(snapshot)) == recovered
        assert sum(a["cycle_id"] == crash_event for a in recovered["awards"]) == 1

        for file in (
            Path(__file__).with_name("vip-alpha-account-fixture.sql"),
            SCHEMA / "marketplace-vip-alpha-staging.sql",
            Path(__file__).with_name("vip-alpha-staging.sql"),
        ):
            result = pg("psql", "-Xq", "-v", "ON_ERROR_STOP=1", "-d", "treasury_src",
                        input=file.read_bytes(), capture_output=True)
            with (out / "vip-test.log").open("ab") as log:
                log.write(result.stdout + result.stderr)

        vip_account, vip_nonce, vip_request = (str(uuid4()) for _ in range(3))
        query(f"""
            INSERT INTO data."Account" VALUES ('{vip_account}',500,40);
            INSERT INTO aether_vip.alpha_binding VALUES (true,'Origin','{vip_nonce}');
            INSERT INTO aether_vip.product VALUES (7,100,true),(30,300,true);
        """)
        vip_call = f"SELECT aether_vip.buy_alpha('Origin','{vip_nonce}','{vip_account}','{vip_request}',7::smallint);"
        with ThreadPoolExecutor(max_workers=8) as pool:
            vip_outcomes = list(pool.map(lambda _: query(vip_call), range(8)))
        assert len(set(vip_outcomes)) == 1
        assert query('SELECT "WCoinC" FROM data."Account"') == "400"
        assert query("SELECT count(*) FROM aether_vip.purchase") == "1"
        docker("stop", "--timeout", "90", container, stdout=subprocess.DEVNULL)
        docker("start", container, stdout=subprocess.DEVNULL)
        ready()
        assert query(vip_call) == vip_outcomes[0]
        assert query('SELECT "WCoinC" FROM data."Account"') == "400"
        assert query("SELECT count(*) FROM aether_vip.purchase") == "1"

        evidence = {"postgres": "17.11", "four_realms": expected, "sha256": digest,
                    "backup_seconds": backup_seconds, "restore_seconds": restore_seconds,
                    "terminal_history_guard_verified": True, "alpha_parallel_calls": 8,
                    "sql_pre_commit_disconnect_rollback": True, "sql_retry_committed_once": True,
                    "vip_parallel_calls": 8, "vip_restart_verified": True,
                    "restart_verified": True, "replay_unchanged": True, "scope": "synthetic PostgreSQL"}
        (out / "result.json").write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
        print(out)
        print(json.dumps(evidence))
    finally:
        docker("rm", "-fv", container, stdout=subprocess.DEVNULL)


if __name__ == "__main__":
    main()

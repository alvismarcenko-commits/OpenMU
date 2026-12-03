-- Disposable fixture for the actual native Account column names; no production DB.
CREATE SCHEMA data;
CREATE TABLE data."Account" (
    "Id" uuid PRIMARY KEY, "WCoinC" integer NOT NULL, "WCoinP" integer NOT NULL);

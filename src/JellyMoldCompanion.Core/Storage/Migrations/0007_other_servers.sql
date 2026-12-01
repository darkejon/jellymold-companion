-- Schema version 7. A person's history and reviews of what they watched on other servers, sent by their app so their
-- record is theirs rather than one server's (design §7a). Only adds, like every migration.
--
-- Their viewings are ordinary `viewings` rows with source 'other-server' and source_key '<server id>:<that server's
-- entry id>'; titles this library does not hold are `media` rows with origin 'elsewhere'. This table holds only each
-- server's name as last told, so a record can say where it was watched.
CREATE TABLE other_servers (
    server_id     TEXT PRIMARY KEY,     -- that server's own id: 32 hex characters
    name          TEXT,
    first_seen_at INTEGER NOT NULL,
    updated_at    INTEGER NOT NULL
);

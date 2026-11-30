-- Schema version 6. Each person's own ratings and short reviews of films, episodes and series (design §16 idea 17).
-- Only adds, like every migration.

-- One row a person an item: the rating in half stars × 2 (7 is three and a half stars), the words if any, and when the
-- person gave it, as their app says, so the latest rating wins whichever device reaches the server first. What the item
-- was is kept in `media`, written with the review, so a review outlives the item. A review the person deletes keeps its
-- row as a marker, rating and words cleared, so their other devices hear of it.
CREATE TABLE reviews (
    user_id     TEXT NOT NULL,
    item_id     TEXT NOT NULL,
    rating      INTEGER,                -- 1 to 10; NULL once deleted
    text        TEXT,                   -- at most 280 characters; NULL for none, and once deleted
    rated_at    INTEGER NOT NULL,       -- when the person rated it, or deleted the rating
    deleted     INTEGER NOT NULL DEFAULT 0,
    updated_at  INTEGER NOT NULL,       -- when the server took it
    updated_seq INTEGER NOT NULL,
    PRIMARY KEY (user_id, item_id)
);
CREATE INDEX reviews_seq ON reviews (user_id, updated_seq);

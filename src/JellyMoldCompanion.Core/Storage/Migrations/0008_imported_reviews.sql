-- Schema version 8. Ratings and reviews an import brings in (Letterboxd's, design §8.5), so undoing the import takes
-- back the ones it wrote. Only adds, like every migration.

-- The import that wrote this review, while it is still the import's: cleared when the person rates or deletes it
-- themselves, kept on the marker an undo leaves, so importing the same file again after an undo brings it back.
ALTER TABLE reviews ADD COLUMN import_id TEXT;

-- An import's preview of ratings and reviews, applied exactly as shown when it is committed, beside its viewings.
ALTER TABLE imports ADD COLUMN review_candidates TEXT;

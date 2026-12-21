\set ON_ERROR_STOP on
BEGIN;
CREATE TEMP TABLE queue_review AS
SELECT n AS result_id, now() - (n/10)*interval '1 second' AS received_at,
       (CASE WHEN n%10=0 THEN 1+(n%3) ELSE 8 END)::smallint AS state
FROM generate_series(1,500000) n;
ANALYZE queue_review;
EXPLAIN (ANALYZE,BUFFERS)
SELECT result_id FROM queue_review WHERE state IN (1,2,3,4,7)
ORDER BY received_at DESC,result_id DESC OFFSET 1000 LIMIT 10;
CREATE INDEX queue_review_idx ON queue_review(received_at,result_id) WHERE state IN (1,2,3,4,7);
ANALYZE queue_review;
EXPLAIN (ANALYZE,BUFFERS)
SELECT result_id FROM queue_review WHERE state IN (1,2,3,4,7)
ORDER BY received_at DESC,result_id DESC OFFSET 1000 LIMIT 10;
ROLLBACK;

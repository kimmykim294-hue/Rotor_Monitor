-- Run after deploying the registration guard. Preview only by default.
-- Uses the latest valid result name in the machine's CURRENT process.
-- Existing real names are never changed. Review RETURNING, then change ROLLBACK
-- to COMMIT only when the recovered names are correct.
BEGIN;
UPDATE "machines" AS m
SET "MachineName" = candidate.name, "UpdatedAt" = CURRENT_TIMESTAMP
FROM (
    SELECT m0."MachineId", r."MachineName" AS name
    FROM "machines" m0
    CROSS JOIN LATERAL (
        SELECT e."MachineName"
        FROM "production_result_events" e
        WHERE e."MachineId" = m0."MachineId"
          AND e."ProcessType" = m0."ProcessType"
          AND btrim(e."MachineName") <> ''
          AND upper(btrim(e."MachineName")) <> 'UNKNOWN'
        ORDER BY e."ResultAt" DESC, e."Id" DESC
        LIMIT 1
    ) r
    WHERE upper(btrim(m0."MachineName")) = 'UNKNOWN'
       OR btrim(m0."MachineName") = ''
       OR m0."MachineName" = m0."MachineId"
) candidate
WHERE m."MachineId" = candidate."MachineId"
  AND (upper(btrim(m."MachineName")) = 'UNKNOWN'
       OR btrim(m."MachineName") = '' OR m."MachineName" = m."MachineId")
RETURNING m."MachineId", m."MachineName";
ROLLBACK;

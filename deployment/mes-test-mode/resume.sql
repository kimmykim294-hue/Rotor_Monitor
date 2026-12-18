BEGIN;
SET LOCAL lock_timeout='4s';
ALTER TABLE public.mes_delivery DISABLE TRIGGER mark_mes_test_result;
DROP TRIGGER IF EXISTS pause_mes_claims ON public.mes_delivery;
COMMIT;

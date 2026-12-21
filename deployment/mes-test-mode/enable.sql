BEGIN;
SET LOCAL lock_timeout='4s';
ALTER TABLE public.mes_delivery ADD COLUMN IF NOT EXISTS test_excluded boolean NOT NULL DEFAULT false;
CREATE OR REPLACE FUNCTION public.mark_mes_test_result() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.test_excluded := true;
    NEW.state := public.mes_delivery_state_code('NEEDS_REVIEW');
    NEW.detail := 'TEST MODE - excluded from MES';
    NEW.next_retry_at := 'infinity';
    RETURN NEW;
END $$;
CREATE OR REPLACE FUNCTION public.protect_mes_test_result() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RETURN NULL;
END $$;
CREATE OR REPLACE TRIGGER mark_mes_test_result BEFORE INSERT ON public.mes_delivery
    FOR EACH ROW EXECUTE FUNCTION public.mark_mes_test_result();
CREATE OR REPLACE TRIGGER protect_mes_test_result BEFORE UPDATE ON public.mes_delivery
    FOR EACH ROW WHEN (OLD.test_excluded AND NEW.state<>16) EXECUTE FUNCTION public.protect_mes_test_result();
ALTER TABLE public.mes_delivery ENABLE TRIGGER mark_mes_test_result;
CREATE OR REPLACE FUNCTION public.pause_mes_claims() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RETURN NULL; END $$;
CREATE OR REPLACE TRIGGER pause_mes_claims BEFORE UPDATE ON public.mes_delivery
    FOR EACH ROW WHEN (NEW.state=public.mes_delivery_state_code('SENDING') AND NEW.attempts>OLD.attempts)
    EXECUTE FUNCTION public.pause_mes_claims();
COMMIT;

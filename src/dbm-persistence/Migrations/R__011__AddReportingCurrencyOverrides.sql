-- A company's reporting currency where TMX's CURRENCY tag on its sheets is wrong (code review X1): HMMC has reported in
-- USD since 2025-12-31, but its quarterly sheets say CAD. Set and cleared with `tsx-ops currency-override` (through
-- tsx-aggregator's AdminService) and read with every processed-report query, so a change applies on the next read.
-- Rows are obsoleted, not deleted. The currency is an ISO 4217 code, as in the shared fx_rates table planned for the
-- shared scoring core.
CREATE TABLE IF NOT EXISTS reporting_currency_overrides (
    instrument_id BIGINT NOT NULL REFERENCES instruments (instrument_id),
    currency CHAR(3) NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
    reason VARCHAR(200) NOT NULL,
    created_date TIMESTAMPTZ NOT NULL,
    obsoleted_date TIMESTAMPTZ NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS uniq_current_reporting_currency_override
    ON reporting_currency_overrides (instrument_id) WHERE obsoleted_date IS NULL;

-- BillBox · IRD Taxpayer Incentive Gift Programme 2083
-- PostgreSQL 15+. Mirrors src/BillBox.Lottery/Entities.cs (one table per entity, snake_case columns).
-- The API still runs on the JSON file store; this is the target schema for the EF Core + Postgres move.
-- Rule codes in comments refer to docs/VALIDATION_MATRIX.md.

CREATE TYPE entry_channel     AS ENUM ('digital', 'cash');
CREATE TYPE payment_instrument AS ENUM ('cash', 'qr', 'mobile_banking', 'wallet', 'card', 'other');
CREATE TYPE invoice_kind      AS ENUM ('unknown', 'pan_invoice', 'vat_invoice', 'abbreviated_tax_invoice', 'cash_memo', 'estimate');
CREATE TYPE seller_category   AS ENUM ('general', 'telecom', 'internet', 'electricity', 'vehicle', 'airline', 'government');
CREATE TYPE bill_entry_status AS ENUM ('draft', 'ineligible', 'pending_registration', 'registered', 'auto_enrolled', 'expired');
CREATE TYPE coupon_source     AS ENUM ('ird_portal', 'psp_auto');
CREATE TYPE coupon_status     AS ENUM ('active', 'won', 'claimed', 'forfeited', 'lost');
CREATE TYPE draw_cycle_status AS ENUM ('upcoming', 'open', 'closed', 'drawn', 'announced', 'settled');
CREATE TYPE date_source       AS ENUM ('rule', 'official');
CREATE TYPE prize_tier        AS ENUM ('daily', 'bumper');
CREATE TYPE claim_status      AS ENUM ('draft', 'pre_submitted', 'iro_verified', 'paid', 'rejected', 'forfeited');
CREATE TYPE id_document_kind  AS ENUM ('citizenship', 'national_id', 'passport', 'driving_licence');

-- One row per BS half-month. Generated from bs-calendar.json; official rows override draw_date/announced_on.
CREATE TABLE draw_cycle (
    id                      varchar(10)  PRIMARY KEY,                       -- '2083-08-H2'
    bs_year                 smallint     NOT NULL CHECK (bs_year BETWEEN 2050 AND 2099),
    bs_month                smallint     NOT NULL CHECK (bs_month BETWEEN 1 AND 12),
    half                    smallint     NOT NULL CHECK (half IN (1, 2)),
    start_bs                char(10)     NOT NULL,                          -- '2083/08/16'
    end_bs                  char(10)     NOT NULL,
    start_ad                date         NOT NULL,
    end_ad                  date         NOT NULL,
    registration_closes_at  timestamptz  NOT NULL,                          -- end_ad 23:59:59.999 +05:45 (W03)
    draw_date               date         NOT NULL,
    draw_date_source        date_source  NOT NULL DEFAULT 'rule',
    announced_on            date,
    daily_prize_count       smallint     NOT NULL CHECK (daily_prize_count BETWEEN 14 AND 17),
    bumper_prize_count      smallint     NOT NULL DEFAULT 1 CHECK (bumper_prize_count = 1),
    status                  draw_cycle_status NOT NULL DEFAULT 'open',
    claim_deadline          date GENERATED ALWAYS AS (COALESCE(announced_on, draw_date) + 15) STORED,   -- C04
    UNIQUE (bs_year, bs_month, half),
    CHECK (end_ad >= start_ad),
    CHECK (daily_prize_count = end_ad - start_ad + 1),
    CHECK (draw_date > end_ad)
);
CREATE INDEX ix_draw_cycle_dates ON draw_cycle (start_ad, end_ad);

CREATE TABLE bill_entry (
    id              uuid         PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id         varchar(32)  NOT NULL,
    channel         entry_channel      NOT NULL,
    instrument      payment_instrument NOT NULL,
    bill_number     varchar(50)  NOT NULL CHECK (length(bill_number) > 0),                 -- E18
    seller_pan      char(9)      NOT NULL CHECK (seller_pan ~ '^[0-9]{9}$'),               -- E04
    seller_name     varchar(200),
    invoice_kind    invoice_kind     NOT NULL DEFAULT 'unknown',
    seller_category seller_category  NOT NULL DEFAULT 'general',
    bill_date_ad    date         NOT NULL,
    bill_date_bs    char(10)     CHECK (bill_date_bs ~ '^20[5-9][0-9]/[01][0-9]/[0-3][0-9]$'),
    total_amount    numeric(12,2) NOT NULL CHECK (total_amount >= 0),
    currency_code   char(3)      NOT NULL DEFAULT 'NPR',
    country_code    char(2)      NOT NULL DEFAULT 'NP',
    buyer_pan       char(9)      CHECK (buyer_pan ~ '^[0-9]{9}$'),
    buyer_is_business boolean,
    payer_name      varchar(100),
    payer_mobile    char(10)     CHECK (payer_mobile ~ '^9[678][0-9]{8}$'),                -- P02
    payer_province  smallint     CHECK (payer_province BETWEEN 1 AND 7),                   -- P03
    payer_district  varchar(60),
    payer_location  varchar(200),
    draw_cycle_id   varchar(10)  REFERENCES draw_cycle (id),
    duplicate_key   varchar(80)  NOT NULL,                                                 -- E19: pan|BILLNO|2083/84
    status          bill_entry_status NOT NULL DEFAULT 'draft',
    created_at      timestamptz  NOT NULL DEFAULT now(),
    registered_at   timestamptz,
    -- An eligible entry must satisfy the hard rules; ineligible/draft rows are kept for the user's history.
    CONSTRAINT ck_eligible CHECK (status IN ('draft', 'ineligible', 'expired') OR (
        total_amount > 100                                                                 -- E02
        AND seller_category = 'general'                                                    -- E08/E09
        AND invoice_kind NOT IN ('cash_memo', 'estimate')                                  -- E06
        AND country_code = 'NP' AND currency_code = 'NPR'                                  -- E12/E13
        AND COALESCE(buyer_is_business, false) = false)),                                  -- E10
    CONSTRAINT ck_channel CHECK ((channel = 'cash') = (instrument = 'cash')),
    CONSTRAINT ck_auto_enrolled_digital CHECK (status <> 'auto_enrolled' OR channel = 'digital'),
    CONSTRAINT ck_pending_cash CHECK (status NOT IN ('pending_registration', 'registered') OR channel = 'cash')
);
-- One bill, one coupon (E19/E20): a seller's bill number can only be entered once per fiscal year, by anyone.
CREATE UNIQUE INDEX ux_bill_entry_duplicate ON bill_entry (duplicate_key) WHERE status NOT IN ('draft', 'ineligible');
CREATE INDEX ix_bill_entry_user ON bill_entry (user_id, created_at DESC);
CREATE INDEX ix_bill_entry_cycle ON bill_entry (draw_cycle_id) WHERE status IN ('registered', 'auto_enrolled');

CREATE TABLE coupon (
    id             uuid         PRIMARY KEY DEFAULT gen_random_uuid(),
    code           char(12)     NOT NULL UNIQUE CHECK (code ~ '^[0-9]{12}$'),             -- C01
    bill_entry_id  uuid         NOT NULL UNIQUE REFERENCES bill_entry (id) ON DELETE CASCADE,   -- 1 bill = 1 coupon
    draw_cycle_id  varchar(10)  NOT NULL REFERENCES draw_cycle (id),
    source         coupon_source NOT NULL,
    status         coupon_status NOT NULL DEFAULT 'active',
    won_tier       prize_tier,
    issued_at      timestamptz  NOT NULL DEFAULT now(),
    CHECK ((status IN ('won', 'claimed', 'forfeited')) = (won_tier IS NOT NULL))
);
CREATE INDEX ix_coupon_cycle_status ON coupon (draw_cycle_id, status);

CREATE TABLE claim (
    id                    uuid          PRIMARY KEY DEFAULT gen_random_uuid(),
    coupon_id             uuid          NOT NULL REFERENCES coupon (id),
    user_id               varchar(32)   NOT NULL,
    tier                  prize_tier    NOT NULL,
    gross_amount          numeric(12,2) NOT NULL,
    tax_withheld          numeric(12,2) NOT NULL,
    net_amount            numeric(12,2) NOT NULL,
    coupon_code           char(12)      NOT NULL,
    seller_pan            char(9)       NOT NULL,
    amount                numeric(12,2) NOT NULL,
    claimant_name         varchar(100)  NOT NULL,
    claimant_address      varchar(200),
    claimant_phone        char(10)      NOT NULL CHECK (claimant_phone ~ '^9[678][0-9]{8}$'),   -- C15
    personal_pan          char(9)       CHECK (personal_pan ~ '^[0-9]{9}$'),                    -- C06
    bank_name             varchar(100)  NOT NULL,
    bank_branch           varchar(100)  NOT NULL,
    bank_account_last4    char(4),                                   -- minimal PII: full number never stored
    bill_image_bytes      integer       CHECK (bill_image_bytes < 5242880),                  -- C10
    bill_image_type       varchar(16)   CHECK (bill_image_type IN ('image/jpeg', 'image/png', 'image/webp')),
    has_original_bill     boolean       NOT NULL DEFAULT false,
    has_pan_card          boolean       NOT NULL DEFAULT false,
    id_document           id_document_kind,
    iro_office            varchar(100),
    status                claim_status  NOT NULL DEFAULT 'draft',
    submitted_at          timestamptz,
    deadline              date          NOT NULL,
    CHECK (net_amount = gross_amount - tax_withheld),
    CHECK (tax_withheld = ceil(gross_amount * 0.25)),                                         -- C17
    CHECK (status = 'draft' OR personal_pan IS NOT NULL),                                     -- C06
    CHECK (status NOT IN ('pre_submitted', 'iro_verified', 'paid') OR submitted_at::date <= deadline)   -- C04 (UTC date; app checks Nepal date)
);
-- At most one live claim per coupon (C03).
CREATE UNIQUE INDEX ux_claim_coupon_live ON claim (coupon_id) WHERE status NOT IN ('rejected', 'draft');

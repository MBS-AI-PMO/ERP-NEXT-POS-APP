namespace TillPOS.Data;

/// <summary>Schema versions; index i upgrades user_version i → i+1. Never edit a shipped entry — append.</summary>
internal static class Migrations
{
    public static readonly string[] All =
    [
        """
        CREATE TABLE item (
            id INTEGER PRIMARY KEY,
            item_code TEXT NOT NULL UNIQUE,
            item_name TEXT NOT NULL,
            item_group TEXT NOT NULL,
            brand TEXT,
            stock_uom TEXT NOT NULL,
            disabled INTEGER NOT NULL,
            is_sales_item INTEGER NOT NULL);
        CREATE VIRTUAL TABLE item_fts USING fts5(item_name, tokenize = 'unicode61 remove_diacritics 2');
        CREATE TABLE item_barcode (barcode TEXT PRIMARY KEY, item_code TEXT NOT NULL, uom TEXT);
        CREATE INDEX ix_item_barcode_item ON item_barcode(item_code);
        CREATE TABLE item_uom (item_code TEXT NOT NULL, uom TEXT NOT NULL, conversion_factor TEXT NOT NULL, PRIMARY KEY (item_code, uom));
        CREATE TABLE item_tax (
            parent_type TEXT NOT NULL, parent TEXT NOT NULL, idx INTEGER NOT NULL,
            item_tax_template TEXT NOT NULL, tax_category TEXT, valid_from TEXT,
            PRIMARY KEY (parent_type, parent, idx));
        CREATE TABLE item_price (
            name TEXT PRIMARY KEY, item_code TEXT NOT NULL, uom TEXT,
            price_list_rate TEXT NOT NULL, valid_from TEXT, valid_upto TEXT);
        CREATE INDEX ix_item_price_item ON item_price(item_code);
        CREATE TABLE item_group (name TEXT PRIMARY KEY, parent TEXT, lft INTEGER NOT NULL, rgt INTEGER NOT NULL);
        CREATE TABLE pricing_rule (name TEXT PRIMARY KEY, json TEXT NOT NULL);
        CREATE TABLE item_tax_template (name TEXT PRIMARY KEY, json TEXT NOT NULL);
        CREATE TABLE sales_tax_template (name TEXT PRIMARY KEY, json TEXT NOT NULL);
        CREATE TABLE kv (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """,
        """
        CREATE TABLE receipt (
            client_id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            return_against TEXT,
            shift_client_id TEXT NOT NULL,
            created_at TEXT NOT NULL,
            json TEXT NOT NULL,
            sync_status TEXT NOT NULL DEFAULT 'Pending',
            erp_name TEXT,
            last_error TEXT,
            attempts INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX ix_receipt_status ON receipt(sync_status, created_at);
        CREATE INDEX ix_receipt_shift ON receipt(shift_client_id);
        CREATE INDEX ix_receipt_return_against ON receipt(return_against);
        """,
        """
        CREATE TABLE held_cart (id TEXT PRIMARY KEY, label TEXT NOT NULL, held_at TEXT NOT NULL, json TEXT NOT NULL);
        """,
        """
        CREATE TABLE shift (
            client_id TEXT PRIMARY KEY,
            opened_at TEXT NOT NULL,
            closed_at TEXT,
            opening_json TEXT NOT NULL,
            closing_json TEXT,
            sync_status TEXT NOT NULL DEFAULT 'Pending',
            erp_opening TEXT,
            erp_closing TEXT,
            last_error TEXT);
        """,
        """
        CREATE TABLE cashier (id TEXT PRIMARY KEY, json TEXT NOT NULL);
        CREATE TABLE approval_log (id TEXT PRIMARY KEY, at TEXT NOT NULL, json TEXT NOT NULL, synced INTEGER NOT NULL DEFAULT 0);
        """,
        // Plan 2b upload state. A shift uploads two documents (opening, closing), each with its own status; their ERPNext
        // names go in the existing erp_opening / erp_closing columns. next_attempt_at (UTC, ISO 8601) is the per-document backoff.
        """
        ALTER TABLE receipt ADD COLUMN next_attempt_at TEXT;
        ALTER TABLE shift ADD COLUMN opening_status TEXT NOT NULL DEFAULT 'Pending';
        ALTER TABLE shift ADD COLUMN closing_status TEXT NOT NULL DEFAULT 'Pending';
        ALTER TABLE shift ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE shift ADD COLUMN next_attempt_at TEXT;
        ALTER TABLE approval_log ADD COLUMN erp_name TEXT;
        ALTER TABLE approval_log ADD COLUMN sync_status TEXT NOT NULL DEFAULT 'Pending';
        ALTER TABLE approval_log ADD COLUMN last_error TEXT;
        ALTER TABLE approval_log ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE approval_log ADD COLUMN next_attempt_at TEXT;
        UPDATE approval_log SET sync_status = 'Synced' WHERE synced = 1;
        """,
        // Plan 2b Task 5: recent POS Invoices of the other tills (read-only copies, for cross-till returns). posting is ERPNext's
        // posting date and time ("yyyy-MM-dd HH:mm:ss", shop time); json holds the whole invoice (lines, payments).
        """
        CREATE TABLE remote_receipt (
            erp_name TEXT PRIMARY KEY COLLATE NOCASE,
            client_request_id TEXT,
            till TEXT,
            pos_profile TEXT,
            posting TEXT NOT NULL,
            customer TEXT,
            grand_total TEXT NOT NULL,
            rounded_total TEXT NOT NULL,
            is_return INTEGER NOT NULL,
            return_against TEXT,
            json TEXT NOT NULL,
            fetched_at TEXT NOT NULL);
        CREATE INDEX ix_remote_receipt_client ON remote_receipt(client_request_id COLLATE NOCASE);
        CREATE INDEX ix_remote_receipt_return_against ON remote_receipt(return_against COLLATE NOCASE);
        CREATE INDEX ix_remote_receipt_posting ON remote_receipt(posting);
        """,
        // Plan 2b fix wave 2: unknown outcomes in a row per document (no answer to a write); after 3 the uploader escalates.
        """
        ALTER TABLE receipt ADD COLUMN unknown_attempts INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE shift ADD COLUMN unknown_attempts INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE approval_log ADD COLUMN unknown_attempts INTEGER NOT NULL DEFAULT 0;
        """,
        // Plan 2b fix wave 3: the status a document had before it was marked handled (Un-handle restores it), and each shift
        // document's own error (last_error stays, mirroring the latest one).
        """
        ALTER TABLE receipt ADD COLUMN status_before_handled TEXT;
        ALTER TABLE approval_log ADD COLUMN status_before_handled TEXT;
        ALTER TABLE shift ADD COLUMN opening_before_handled TEXT;
        ALTER TABLE shift ADD COLUMN closing_before_handled TEXT;
        ALTER TABLE shift ADD COLUMN opening_error TEXT;
        ALTER TABLE shift ADD COLUMN closing_error TEXT;
        UPDATE shift SET opening_error = last_error WHERE opening_status <> 'Synced';
        UPDATE shift SET closing_error = last_error WHERE opening_status = 'Synced';
        """,
        // 0.4.0: when each document reached ERPNext (UTC, ISO 8601), for "N uploaded today" and the Sync status window.
        // Documents synced before this stay NULL (not counted as today's).
        """
        ALTER TABLE receipt ADD COLUMN synced_at TEXT;
        ALTER TABLE shift ADD COLUMN opening_synced_at TEXT;
        ALTER TABLE shift ADD COLUMN closing_synced_at TEXT;
        ALTER TABLE approval_log ADD COLUMN synced_at TEXT;
        CREATE INDEX ix_receipt_synced_at ON receipt(synced_at);
        """,
        // 0.4.4: delivery bills kept on the till until paid (json = the Delivery record).
        """
        CREATE TABLE delivery (client_id TEXT PRIMARY KEY, status TEXT NOT NULL, created_at TEXT NOT NULL, json TEXT NOT NULL);
        CREATE INDEX ix_delivery_status ON delivery(status, created_at);
        """,
        // 1.2.0: holds and recalls counted on the shift report.
        """
        CREATE TABLE shift_event (id INTEGER PRIMARY KEY AUTOINCREMENT, shift_client_id TEXT NOT NULL, kind TEXT NOT NULL,
            cashier TEXT NOT NULL, at TEXT NOT NULL);
        CREATE INDEX ix_shift_event_shift ON shift_event(shift_client_id);
        """,
        // 1.3.0: Pricing Rules whose rows name a unit are applied now; download every rule again (rules are only re-read
        // when they change, so the ones stored before as "not supported" would otherwise stay so).
        """
        DELETE FROM kv WHERE key = 'sync_mark:Pricing Rule';
        """,
        // 1.4.0: Day End reports. Shifts closed before this version already printed their reports: they stay off the first one.
        """
        CREATE TABLE day_end (id INTEGER PRIMARY KEY AUTOINCREMENT, ran_at TEXT NOT NULL, run_by TEXT NOT NULL, json TEXT NOT NULL);
        ALTER TABLE shift ADD COLUMN day_end_id INTEGER;
        UPDATE shift SET day_end_id = 0 WHERE closed_at IS NOT NULL;
        """,
        // 1.5.0: ERPNext's customers, searched by name, phone (national digits) or loyalty member number.
        """
        CREATE TABLE customer (name TEXT PRIMARY KEY, customer_name TEXT NOT NULL, mobile TEXT, mobile_digits TEXT, member_no TEXT,
            customer_group TEXT);
        CREATE INDEX ix_customer_member ON customer(member_no);
        """,
        // Reports: the supervisor's Reports window searches bills and approvals by date.
        """
        CREATE INDEX IF NOT EXISTS ix_receipt_created ON receipt(created_at);
        CREATE INDEX IF NOT EXISTS ix_approval_at ON approval_log(at);
        """,
    ];
}

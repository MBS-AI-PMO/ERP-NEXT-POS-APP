// Creates the ERPNext metadata TillPOS needs (idempotent). Run by an admin:
//   node erpnext-setup.mjs <config.json>
// config.json: { "BaseUrl": "https://…/", "ApiKey": "…", "ApiSecret": "…" }  (the user needs System Manager)
// It never touches transactions. It creates (only when missing) the Custom Fields, the "TillPOS Approval" and "POS Cashier"
// DocTypes, the optional cashiers from the config and the "Rounding" Mode of Payment, and adds the till role's permission rows on POS Cashier and TillPOS
// Approval (existing permission rows are kept exactly as they are; rows are only appended). Then it reports, read-only, what is
// still to be done by hand.
import { readFileSync } from 'node:fs';

const cfg = JSON.parse(readFileSync(process.argv[2], 'utf8'));
const base = cfg.BaseUrl.replace(/\/$/, '');
const headers = { Authorization: `token ${cfg.ApiKey}:${cfg.ApiSecret}`, Accept: 'application/json', 'Content-Type': 'application/json' };

async function call(method, path, body) {
  const res = await fetch(base + path, { method, headers, body: body ? JSON.stringify(body) : undefined });
  const text = await res.text();
  let json; try { json = JSON.parse(text); } catch { json = { raw: text.slice(0, 300) }; }
  if (!res.ok) throw new Error(`${method} ${path} -> ${res.status}: ${json._error_message ?? json.exception ?? json.raw ?? text.slice(0, 300)}`);
  return json;
}
const exists = async (doctype, name) => {
  const r = await fetch(`${base}/api/resource/${encodeURIComponent(doctype)}/${encodeURIComponent(name)}`, { headers });
  return r.status === 200;
};

const customFields = [
  { dt: 'POS Invoice', fieldname: 'custom_till', label: 'Till', fieldtype: 'Data', read_only: 1, insert_after: 'posa_client_request_id', description: 'TillPOS till number, e.g. TILL1' },
  { dt: 'POS Opening Shift', fieldname: 'custom_offline_id', label: 'Offline ID', fieldtype: 'Data', read_only: 1, unique: 1, insert_after: 'pos_profile', description: 'TillPOS shift id' },
  { dt: 'POS Closing Shift', fieldname: 'custom_offline_id', label: 'Offline ID', fieldtype: 'Data', read_only: 1, unique: 1, insert_after: 'pos_profile', description: 'TillPOS shift id' },
  // 1.2.0: the cashiers (the user field stays the till's ERPNext user, which POS Awesome uses for its own checks).
  { dt: 'POS Opening Shift', fieldname: 'custom_opened_by', label: 'Opened By', fieldtype: 'Data', read_only: 1, in_list_view: 1, in_standard_filter: 1, insert_after: 'user', description: 'TillPOS cashier who opened the shift' },
  { dt: 'POS Opening Shift', fieldname: 'custom_opened_by_user', label: 'Opened By (User)', fieldtype: 'Data', read_only: 1, insert_after: 'custom_opened_by' },
  { dt: 'POS Closing Shift', fieldname: 'custom_opened_by', label: 'Opened By', fieldtype: 'Data', read_only: 1, in_list_view: 1, in_standard_filter: 1, insert_after: 'user', description: 'TillPOS cashier who opened the shift' },
  { dt: 'POS Closing Shift', fieldname: 'custom_closed_by', label: 'Closed By', fieldtype: 'Data', read_only: 1, in_list_view: 1, in_standard_filter: 1, insert_after: 'custom_opened_by', description: 'TillPOS cashier who closed the shift' },
  { dt: 'POS Closing Shift', fieldname: 'custom_closed_by_user', label: 'Closed By (User)', fieldtype: 'Data', read_only: 1, insert_after: 'custom_closed_by' },
  { dt: 'POS Closing Shift', fieldname: 'custom_cashier_sales', label: 'Sales by Cashier', fieldtype: 'Small Text', read_only: 1, insert_after: 'custom_closed_by_user', description: 'Bills and total per cashier in the shift' },
];

for (const f of customFields) {
  const name = `${f.dt}-${f.fieldname}`;
  if (await exists('Custom Field', name)) { console.log(`ok   Custom Field ${name} exists`); continue; }
  await call('POST', '/api/resource/Custom Field', { doctype: 'Custom Field', ...f });
  console.log(`made Custom Field ${name}`);
}

const approvalDoctype = {
  doctype: 'DocType', name: 'TillPOS Approval', module: 'Selling', custom: 1, is_submittable: 0,
  autoname: 'TPA-.#####', title_field: 'action', track_changes: 1,
  description: 'Supervisor approvals and failed PIN attempts recorded by TillPOS tills',
  fields: [
    { fieldname: 'action', label: 'Action', fieldtype: 'Data', reqd: 1, in_list_view: 1 },
    { fieldname: 'cashier', label: 'Cashier', fieldtype: 'Data', in_list_view: 1 },
    { fieldname: 'supervisor', label: 'Supervisor', fieldtype: 'Data', in_list_view: 1 },
    { fieldname: 'shift', label: 'Shift', fieldtype: 'Link', options: 'POS Opening Shift' },
    { fieldname: 'invoice', label: 'Invoice', fieldtype: 'Link', options: 'POS Invoice' },
    { fieldname: 'item_code', label: 'Item', fieldtype: 'Link', options: 'Item' },
    { fieldname: 'amount', label: 'Amount', fieldtype: 'Currency', in_list_view: 1 },
    { fieldname: 'reason', label: 'Reason', fieldtype: 'Small Text' },
    { fieldname: 'at', label: 'At', fieldtype: 'Datetime', in_list_view: 1 },
    { fieldname: 'till', label: 'Till', fieldtype: 'Data' },
    { fieldname: 'custom_offline_id', label: 'Offline ID', fieldtype: 'Data', unique: 1, read_only: 1 },
  ],
  permissions: [
    { role: 'System Manager', read: 1, write: 1, create: 1, delete: 1, report: 1, export: 1 },
    { role: 'Accounts Manager', read: 1, report: 1, export: 1 },
  ],
};

if (await exists('DocType', 'TillPOS Approval')) console.log('ok   DocType TillPOS Approval exists');
else { await call('POST', '/api/resource/DocType', approvalDoctype); console.log('made DocType TillPOS Approval'); }

// POS Cashier: the till downloads this list (PIN at permission level 1 so ordinary users cannot read it).
const cashierDoctype = {
  doctype: 'DocType', name: 'POS Cashier', module: 'Selling', custom: 1, is_submittable: 0,
  autoname: 'field:cashier_name', title_field: 'cashier_name', track_changes: 1,
  description: 'Cashiers and supervisors who may log in to TillPOS tills',
  fields: [
    { fieldname: 'cashier_name', label: 'Cashier Name', fieldtype: 'Data', reqd: 1, unique: 1, in_list_view: 1 },
    { fieldname: 'user', label: 'ERPNext User', fieldtype: 'Link', options: 'User', in_list_view: 1 },
    { fieldname: 'pin', label: 'PIN', fieldtype: 'Data', permlevel: 1, description: '4-6 digits, unique across cashiers' },
    { fieldname: 'is_supervisor', label: 'Is Supervisor', fieldtype: 'Check', in_list_view: 1 },
    { fieldname: 'enabled', label: 'Enabled', fieldtype: 'Check', default: '1', in_list_view: 1 },
  ],
  permissions: [
    { role: 'System Manager', read: 1, write: 1, create: 1, delete: 1, report: 1, export: 1 },
    { role: 'System Manager', permlevel: 1, read: 1, write: 1 },
  ],
};
if (await exists('DocType', 'POS Cashier')) console.log('ok   DocType POS Cashier exists');
else { await call('POST', '/api/resource/DocType', cashierDoctype); console.log('made DocType POS Cashier'); }
// 1.7.3: a PIN that opens the till's Reports window and nothing else. Added as a Custom Field, so lists made before it get it too.
if (await exists('Custom Field', 'POS Cashier-custom_reports_only')) console.log('ok   Custom Field POS Cashier-custom_reports_only exists');
else {
  await call('POST', '/api/resource/Custom Field', { doctype: 'Custom Field', dt: 'POS Cashier', fieldname: 'custom_reports_only', label: 'Reports only',
    fieldtype: 'Check', insert_after: 'is_supervisor', in_list_view: 1,
    description: 'This PIN opens Reports on the tills and nothing else. While one is enabled, supervisor PINs do not open Reports. Tills need 1.7.3.' });
  console.log('made Custom Field POS Cashier-custom_reports_only');
}

// Optional cashiers from the config: "Cashiers": [{ "cashier_name": "...", "pin": "1234", "is_supervisor": 0, "user": "..." }]
for (const c of cfg.Cashiers ?? []) {
  if (await exists('POS Cashier', c.cashier_name)) { console.log(`ok   POS Cashier ${c.cashier_name} exists`); continue; }
  await call('POST', '/api/resource/POS Cashier', { doctype: 'POS Cashier', enabled: 1, ...c });
  console.log(`made POS Cashier ${c.cashier_name}`);
}

// Exact permission rows on TillPOS's own two DocTypes. Every flag is spelled out: ERPNext fills a flag left out of a new
// permission row with 1, which once gave the till role write/delete on cashiers (PINs) and delete on approvals.
// The till role needs: POS Cashier read (incl. the PIN at permission level 1), TillPOS Approval read + create.
const tillRole = cfg.TillRole ?? 'TillPOS Device';
const FLAGS = ['read', 'write', 'create', 'delete', 'submit', 'cancel', 'amend', 'report', 'export', 'import', 'share', 'print', 'email'];
const exact = (role, permlevel, granted) => ({ role, permlevel, ...Object.fromEntries(FLAGS.map(f => [f, granted.includes(f) ? 1 : 0])) });
async function ensurePerms(doctype, rows) {
  const dt = (await call('GET', '/api/resource/DocType/' + encodeURIComponent(doctype))).data;
  // Every existing row is sent back whole (all its fields and its name, so ERPNext keeps it); a row for a role/level listed
  // here gets exactly the listed flags; a missing one is appended. Rows for other roles are left as they are.
  const perms = dt.permissions.map(row => ({ ...row }));
  const changes = [];
  for (const want of rows) {
    const row = perms.find(x => x.role === want.role && (x.permlevel ?? 0) === want.permlevel);
    if (!row) { perms.push(want); changes.push(`added ${want.role}@${want.permlevel}`); continue; }
    const diff = FLAGS.filter(f => (row[f] ?? 0) !== want[f]);
    if (diff.length) { for (const f of FLAGS) row[f] = want[f]; changes.push(`set ${want.role}@${want.permlevel} (${diff.join(', ')})`); }
  }
  if (!changes.length) { console.log(`ok   ${doctype} permissions`); return; }
  await call('PUT', '/api/resource/DocType/' + encodeURIComponent(doctype), { permissions: perms });
  console.log(`made ${doctype} permissions: ${changes.join('; ')}`);
}
if (await exists('Role', tillRole)) {
  await ensurePerms('POS Cashier', [
    exact('System Manager', 0, ['read', 'write', 'create', 'delete', 'report', 'export', 'print', 'share']),
    exact('System Manager', 1, ['read', 'write']),
    exact(tillRole, 0, ['read']),
    exact(tillRole, 1, ['read']),
  ]);
  await ensurePerms('TillPOS Approval', [
    exact('System Manager', 0, ['read', 'write', 'create', 'delete', 'report', 'export', 'print', 'share']),
    exact('Accounts Manager', 0, ['read', 'report', 'export', 'print']),
    exact(tillRole, 0, ['read', 'create']),
  ]);
} else console.log(`!!   Role ${tillRole} does not exist — create it (see docs/erpnext-production-setup.md step 2)`);

// The "Rounding" Mode of Payment: an exact card bill whose rounded total is a few fils higher pays those fils in a Rounding row
// (ERPNext refuses a POS Invoice paid below its rounded total), booked to each company's round-off account.
if (await exists('Mode of Payment', 'Rounding')) console.log('ok   Mode of Payment Rounding exists');
else {
  const companies = (await call('GET', '/api/resource/Company?fields=["name","round_off_account"]')).data;
  const missing = companies.filter(c => !c.round_off_account).map(c => c.name);
  if (missing.length) console.log(`!!   Company ${missing.join(', ')} has no Round Off Account — set it, then run this again`);
  else {
    try {
      await call('POST', '/api/resource/Mode of Payment', { mode_of_payment: 'Rounding', type: 'General', enabled: 1,
        accounts: companies.map(c => ({ company: c.name, default_account: c.round_off_account })) });
      console.log('made Mode of Payment Rounding');
    } catch (e) {
      // Creating a Mode of Payment needs Accounts Manager; System Manager alone is refused.
      console.log(`!!   Mode of Payment Rounding not created (${e.message.split(' -> ')[1] ?? e.message}): create it by hand — type General, ` +
        `account = the company's Round Off account (${companies.map(c => c.round_off_account).join(', ')})`);
    }
  }
}

// Report, read-only: things the admin still has to do by hand.
const profiles = await call('GET', '/api/resource/POS Profile?fields=["name","disable_rounded_total","write_off_limit","write_off_account","account_for_change_amount","cost_center","customer"]');
console.log('POS Profiles:', JSON.stringify(profiles.data));
for (const p of profiles.data.filter(p => !p.cost_center))
  console.log(`!!   POS Profile ${p.name} has no Cost Center — set it (e.g. Main - AAML): closing fails on a card bill's Rounding row without it`);
const company = await call('GET', '/api/resource/Company?fields=["name","tax_id"]');
console.log('Company tax_id:', JSON.stringify(company.data));
console.log('Done. Still manual if missing: Company Tax ID (TRN), company address on each POS Profile, POS Cashier doctype + cashiers, Allow Negative Stock, TillPOS Device role for till users.');

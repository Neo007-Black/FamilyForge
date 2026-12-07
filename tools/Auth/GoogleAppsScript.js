// FamilyForge — Google Apps Script for Registration Website, Email Sign-In & Admin Approval
// Attach this script to a Google Sheet (Extensions -> Apps Script), then Deploy -> New deployment -> Web app
// Execute as: Me | Who has access: Anyone

const SHEET_NAME = 'Users';
const CODE_TTL_MINUTES = 10;

function getOrCreateSheet() {
  const ss = SpreadsheetApp.getActiveSpreadsheet();
  let sh = ss.getSheetByName(SHEET_NAME);
  if (!sh) {
    sh = ss.insertSheet(SHEET_NAME);
    sh.appendRow(['Email', 'Approved', 'Expires', 'Code', 'CodeExpires', 'LastSeen', 'Note']);
    sh.getRange(1, 1, 1, 7).setFontWeight('bold');
  }
  return sh;
}

function findRowByEmail(sh, email) {
  const last = sh.getLastRow();
  if (last < 2) return -1;
  const vals = sh.getRange(2, 1, last - 1, 1).getValues();
  for (let i = 0; i < vals.length; i++) {
    if (String(vals[i][0] || '').trim().toLowerCase() === email) return i + 2;
  }
  return -1;
}

function isApprovedRow(sh, row) {
  const approvedVal = sh.getRange(row, 2).getValue();
  const approved = approvedVal === true || String(approvedVal).trim().toLowerCase() === 'true' || String(approvedVal).trim().toLowerCase() === 'yes';
  if (!approved) return { ok: false, reason: 'Your email is pending admin approval.' };

  const exp = sh.getRange(row, 3).getValue();
  if (exp) {
    const expDate = exp instanceof Date ? exp : new Date(String(exp));
    if (!isNaN(expDate.getTime())) {
      expDate.setHours(23, 59, 59, 999);
      if (new Date() > expDate) return { ok: false, reason: 'Your FamilyForge access has expired.' };
    }
  }
  return { ok: true, expires: exp ? Utilities.formatDate(exp instanceof Date ? exp : new Date(String(exp)), Session.getScriptTimeZone(), 'yyyy-MM-dd') : '' };
}

function jsonOut(obj) {
  return ContentService.createTextOutput(JSON.stringify(obj)).setMimeType(ContentService.MimeType.JSON);
}

// ------------------------------------------------------------------ Registration Website (GET)

function doGet() {
  return HtmlService.createHtmlOutput(REGISTER_HTML)
    .setTitle('FamilyForge — Request Access')
    .addMetaTag('viewport', 'width=device-width, initial-scale=1')
    .setXFrameOptionsMode(HtmlService.XFrameOptionsMode.ALLOWALL);
}

function registerUser(data) {
  const lock = LockService.getScriptLock();
  lock.waitLock(10000);
  try {
    const name = String((data && data.name) || '').trim();
    const email = String((data && data.email) || '').trim().toLowerCase();
    const company = String((data && data.company) || '').trim();
    const revit = String((data && data.revit) || '').trim();
    const note = String((data && data.note) || '').trim();

    if (!name) return { ok: false, message: 'Please enter your full name.' };
    if (!email || email.indexOf('@') < 1 || email.indexOf('.') < 1) return { ok: false, message: 'Please enter a valid email address.' };

    const ss = SpreadsheetApp.getActiveSpreadsheet();
    const sh = getOrCreateSheet();
    const row = findRowByEmail(sh, email);

    if (row > 0) {
      const st = isApprovedRow(sh, row);
      if (st.ok) {
        return {
          ok: true,
          alreadyApproved: true,
          message: 'Your email (' + email + ') is already approved! Open Revit -> FamilyForge -> Family Creator and sign in with your email.'
        };
      }
      sh.getRange(row, 6).setValue(new Date());
      return {
        ok: true,
        message: 'Your registration for ' + email + ' is already recorded and pending admin approval.'
      };
    }

    const details = [
      name + (company ? ' (' + company + ')' : ''),
      revit ? 'Revit ' + revit : '',
      note
    ].filter(Boolean).join(' · ');

    sh.appendRow([email, false, '', '', '', new Date(), 'Registered: ' + details]);

    try {
      const adminEmail = Session.getEffectiveUser().getEmail();
      if (adminEmail) {
        MailApp.sendEmail({
          to: adminEmail,
          subject: 'FamilyForge registration request: ' + name + ' (' + email + ')',
          body: 'A new user requested access to FamilyForge:\n\n' +
                'Name: ' + name + '\n' +
                'Email: ' + email + '\n' +
                'Company / Firm: ' + (company || '-') + '\n' +
                'Revit Version(s): ' + (revit || '-') + '\n' +
                'Note: ' + (note || '-') + '\n\n' +
                'To approve, open your Google Sheet and set Approved = TRUE:\n' + ss.getUrl()
        });
      }
    } catch (mailErr) { /* sheet row is saved even if mail quota is hit */ }

    return {
      ok: true,
      message: 'Request submitted for ' + email + '! Once the admin approves your email, you can sign in inside Revit.'
    };
  } catch (err) {
    return { ok: false, message: String(err) };
  } finally {
    lock.releaseLock();
  }
}

// ------------------------------------------------------------------ Revit Add-in API (POST)

function doPost(e) {
  const lock = LockService.getScriptLock();
  lock.waitLock(10000);
  try {
    const body = JSON.parse((e && e.postData && e.postData.contents) || '{}');
    const action = String(body.action || '').trim();
    const email = String(body.email || '').trim().toLowerCase();
    if (!email || email.indexOf('@') < 1) return jsonOut({ ok: false, message: 'Enter a valid email address.' });

    const sh = getOrCreateSheet();
    const row = findRowByEmail(sh, email);

    if (action === 'requestCode') {
      if (row < 0) {
        sh.appendRow([email, false, '', '', '', new Date(), 'Requested access']);
        return jsonOut({ ok: false, message: 'Access request recorded. Ask the admin to approve your email in the sheet.' });
      }
      const st = isApprovedRow(sh, row);
      if (!st.ok) return jsonOut({ ok: false, message: st.reason });

      const code = String(Math.floor(100000 + Math.random() * 900000));
      const exp = new Date(Date.now() + CODE_TTL_MINUTES * 60 * 1000);
      sh.getRange(row, 4).setValue(code);
      sh.getRange(row, 5).setValue(exp);
      MailApp.sendEmail({
        to: email,
        subject: 'FamilyForge verification code: ' + code,
        body: 'Your FamilyForge sign-in code is: ' + code + '\n\nThis code expires in ' + CODE_TTL_MINUTES + ' minutes.'
      });
      return jsonOut({ ok: true, message: 'Verification code sent to ' + email + '.' });
    }

    if (action === 'verifyCode') {
      if (row < 0) return jsonOut({ ok: false, message: 'Email not found.' });
      const st = isApprovedRow(sh, row);
      if (!st.ok) return jsonOut({ ok: false, message: st.reason });

      const code = String(body.code || '').trim();
      const savedCode = String(sh.getRange(row, 4).getValue() || '').trim();
      const savedExp = sh.getRange(row, 5).getValue();
      if (!savedCode || code !== savedCode) return jsonOut({ ok: false, message: 'Invalid verification code.' });
      if (savedExp instanceof Date && new Date() > savedExp) return jsonOut({ ok: false, message: 'Code expired. Request a new code.' });

      sh.getRange(row, 4).setValue('');
      sh.getRange(row, 5).setValue('');
      sh.getRange(row, 6).setValue(new Date());
      return jsonOut({ ok: true, email: email, expires: st.expires, message: 'Signed in.' });
    }

    if (action === 'check') {
      if (row < 0) return jsonOut({ ok: false, message: 'Email is no longer on the approved list.' });
      const st = isApprovedRow(sh, row);
      if (!st.ok) return jsonOut({ ok: false, message: st.reason });
      sh.getRange(row, 6).setValue(new Date());
      return jsonOut({ ok: true, email: email, expires: st.expires });
    }

    return jsonOut({ ok: false, message: 'Unknown action.' });
  } catch (err) {
    return jsonOut({ ok: false, message: String(err) });
  } finally {
    lock.releaseLock();
  }
}

const REGISTER_HTML = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>FamilyForge — Request Access</title>
<style>
  :root {
    --bg: #0d0e11; --panel: #17181c; --input: #111216; --line: #26282e; --line2: #34373e;
    --text: #e8e6e1; --title: #f3efe6; --muted: #8b8f98; --soft: #b9b6ae;
    --gold: #c9a96e; --gold2: #e3c891; --on-gold: #1a1408; --ok: #8fc4a5; --err: #e58b8b;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0; min-height: 100vh; display: flex; align-items: center; justify-content: center; padding: 24px;
    background: radial-gradient(circle at top, #1b1812 0%, var(--bg) 55%);
    color: var(--text); font: 14px/1.5 "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif;
  }
  .card {
    width: 100%; max-width: 480px; background: var(--panel); border: 1px solid var(--line);
    border-radius: 16px; padding: 28px 30px; box-shadow: 0 24px 60px rgba(0,0,0,0.55);
  }
  .brand { display: flex; align-items: center; gap: 12px; margin-bottom: 18px; }
  .wordmark { letter-spacing: 3px; font-size: 12px; color: var(--title); font-weight: 600; }
  .sub { font-size: 11.5px; color: var(--muted); }
  h1 { font-family: Georgia, "Palatino Linotype", serif; font-weight: 400; font-size: 28px; margin: 0 0 6px; color: var(--title); }
  .lead { color: var(--soft); margin: 0 0 20px; font-size: 13.5px; }
  label.lbl { display: block; font-size: 10.5px; letter-spacing: 1.6px; text-transform: uppercase; color: var(--muted); margin: 14px 0 6px; }
  input, textarea {
    width: 100%; font: inherit; color: var(--text); background: var(--input);
    border: 1px solid var(--line2); border-radius: 9px; padding: 10px 12px; outline: none;
  }
  input:focus, textarea:focus { border-color: var(--gold); box-shadow: 0 0 0 3px rgba(201,169,110,0.14); }
  .chips { display: flex; flex-wrap: wrap; gap: 8px; }
  .chip { display: inline-flex; align-items: center; gap: 6px; padding: 6px 11px; border-radius: 8px; border: 1px solid var(--line2); background: var(--input); cursor: pointer; font-size: 12.5px; color: var(--soft); user-select: none; }
  .chip input { width: auto; accent-color: var(--gold); margin: 0; }
  .btn {
    margin-top: 20px; width: 100%; padding: 12px 18px; border: none; border-radius: 10px;
    background: var(--gold); color: var(--on-gold); font: inherit; font-weight: 600; font-size: 14px; cursor: pointer;
  }
  .btn:hover:not(:disabled) { filter: brightness(1.08); }
  .btn:disabled { opacity: 0.55; cursor: default; }
  .msg { margin-top: 14px; padding: 10px 12px; border-radius: 9px; font-size: 13px; display: none; }
  .msg.ok { display: block; color: var(--ok); background: rgba(143,196,165,0.1); border: 1px solid rgba(143,196,165,0.35); }
  .msg.err { display: block; color: var(--err); background: rgba(229,139,139,0.1); border: 1px solid rgba(229,139,139,0.35); }
  .foot { margin-top: 18px; text-align: center; font-size: 11.5px; color: var(--muted); }
</style>
</head>
<body>
  <div class="card">
    <div class="brand">
      <svg width="30" height="30" viewBox="0 0 32 32" aria-hidden="true">
        <polygon points="16,2 28,9 28,23 16,30 4,23 4,9" fill="none" stroke="#c9a96e" stroke-width="2"/>
        <polyline points="4,9 16,16 28,9" fill="none" stroke="#c9a96e" stroke-width="2"/>
        <line x1="16" y1="16" x2="16" y2="30" stroke="#c9a96e" stroke-width="2"/>
      </svg>
      <div>
        <div class="wordmark">FAMILYFORGE</div>
        <div class="sub">AI Family Creator for Autodesk Revit 2022–2026</div>
      </div>
    </div>
    <h1>Request Access</h1>
    <p class="lead">Register your email to get access to FamilyForge. Once approved, you can sign in inside Revit with a 6-digit verification code.</p>

    <form id="regForm">
      <label class="lbl" for="name">Full name *</label>
      <input id="name" required placeholder="e.g. Kyaw Thu">

      <label class="lbl" for="email">Email address *</label>
      <input id="email" type="email" required placeholder="name@company.com">

      <label class="lbl" for="company">Company / Firm</label>
      <input id="company" placeholder="e.g. Studio / BIM Team">

      <label class="lbl">Revit version(s)</label>
      <div class="chips">
        <label class="chip"><input type="checkbox" name="revit" value="2022">2022</label>
        <label class="chip"><input type="checkbox" name="revit" value="2023">2023</label>
        <label class="chip"><input type="checkbox" name="revit" value="2024">2024</label>
        <label class="chip"><input type="checkbox" name="revit" value="2025" checked>2025</label>
        <label class="chip"><input type="checkbox" name="revit" value="2026">2026</label>
      </div>

      <label class="lbl" for="note">Note (optional)</label>
      <textarea id="note" rows="2" placeholder="Role or project note"></textarea>

      <button class="btn" id="submitBtn" type="submit">Request Access</button>
    </form>
    <div class="msg" id="msg"></div>
    <div class="foot">FamilyForge v2.0.0 · Created by TYRO</div>
  </div>

<script>
  const form = document.getElementById('regForm');
  const btn = document.getElementById('submitBtn');
  const msg = document.getElementById('msg');
  form.addEventListener('submit', e => {
    e.preventDefault();
    const revit = Array.from(document.querySelectorAll('input[name=revit]:checked')).map(x => x.value).join(', ');
    btn.disabled = true; btn.textContent = 'Submitting...';
    msg.className = 'msg'; msg.textContent = '';
    const payload = {
      name: document.getElementById('name').value,
      email: document.getElementById('email').value,
      company: document.getElementById('company').value,
      revit,
      note: document.getElementById('note').value
    };
    google.script.run
      .withSuccessHandler(res => {
        btn.disabled = false; btn.textContent = 'Request Access';
        msg.className = 'msg ' + (res && res.ok ? 'ok' : 'err');
        msg.textContent = (res && res.message) || 'Done.';
        if (res && res.ok && !res.alreadyApproved) form.reset();
      })
      .withFailureHandler(err => {
        btn.disabled = false; btn.textContent = 'Request Access';
        msg.className = 'msg err';
        msg.textContent = (err && err.message) || String(err);
      })
      .registerUser(payload);
  });
</script>
</body>
</html>`;

// FamilyForge — Google Apps Script for Registration Website, Email Sign-In & Single-Device Session Lock
// Attach this script to a Google Sheet (Extensions -> Apps Script), then Deploy -> Manage deployments -> New version

const SHEET_NAME = 'Users';
const CODE_TTL_MINUTES = 10;
const MAX_CODE_ATTEMPTS = 5;
const APP_KEY = 'FF2_9f8a7c6e4d2b1a0987654321fedcba98';
const DOWNLOAD_URL = 'https://github.com/Neo007-Black/FamilyForge-Download/releases/latest/download/FamilyForge-Setup.exe';
const ISSUES_SHEET_NAME = 'Issues';
const AUTO_APPROVE = true;
const AUTO_APPROVE_DAYS = 30;
const CONTACT_EMAIL = 'tyrotechsupport@gmail.com';

// Columns:
// 1:Email | 2:Approved | 3:Expires | 4:Code | 5:CodeExpires | 6:LastSeen | 7:Note | 8:DeviceId | 9:DeviceName | 10:SessionToken | 11:FailedAttempts
function getOrCreateSheet() {
  const ss = SpreadsheetApp.getActiveSpreadsheet();
  let sh = ss.getSheetByName(SHEET_NAME);
  if (!sh) {
    sh = ss.insertSheet(SHEET_NAME);
    sh.appendRow(['Email', 'Approved', 'Expires', 'Code', 'CodeExpires', 'LastSeen', 'Note', 'DeviceId', 'DeviceName', 'SessionToken', 'FailedAttempts']);
    sh.getRange(1, 1, 1, 11).setFontWeight('bold');
  } else if (sh.getLastColumn() < 11) {
    const headers = ['Email', 'Approved', 'Expires', 'Code', 'CodeExpires', 'LastSeen', 'Note', 'DeviceId', 'DeviceName', 'SessionToken', 'FailedAttempts'];
    for (let c = 1; c <= 11; c++) {
      if (!sh.getRange(1, c).getValue()) sh.getRange(1, c).setValue(headers[c - 1]).setFontWeight('bold');
    }
  }
  return sh;
}

function getOrCreateIssuesSheet() {
  const ss = SpreadsheetApp.getActiveSpreadsheet();
  let sh = ss.getSheetByName(ISSUES_SHEET_NAME);
  const headers = ['Timestamp', 'Email', 'Device', 'AppVersion', 'RevitVersion', 'Provider', 'ErrorSummary', 'UserNote', 'Diagnostics'];
  if (!sh) {
    sh = ss.insertSheet(ISSUES_SHEET_NAME);
    sh.appendRow(headers);
    sh.getRange(1, 1, 1, headers.length).setFontWeight('bold');
  } else if (sh.getLastColumn() < headers.length) {
    for (let c = 1; c <= headers.length; c++) {
      if (!sh.getRange(1, c).getValue()) sh.getRange(1, c).setValue(headers[c - 1]).setFontWeight('bold');
    }
  }
  return sh;
}

// Prevent Google Sheets formula injection (=, +, -, @)
function safeCell(v) {
  const s = String(v || '').trim();
  return /^[=+\-@]/.test(s) ? "'" + s : s;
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
  if (!approved) return { ok: false, expired: false, reason: 'Your email is not currently approved. Contact ' + CONTACT_EMAIL + ' for access.' };

  const exp = sh.getRange(row, 3).getValue();
  if (exp) {
    const expDate = exp instanceof Date ? exp : new Date(String(exp));
    if (!isNaN(expDate.getTime())) {
      expDate.setHours(23, 59, 59, 999);
      if (new Date() > expDate) {
        return {
          ok: false,
          expired: true,
          reason: 'Your 30-day FamilyForge access has expired. Contact ' + CONTACT_EMAIL + ' to renew or extend access.'
        };
      }
    }
  }
  return { ok: true, expired: false, expires: exp ? Utilities.formatDate(exp instanceof Date ? exp : new Date(String(exp)), Session.getScriptTimeZone(), 'yyyy-MM-dd') : '' };
}

function isRateLimited(key, limit, seconds) {
  try {
    const cache = CacheService.getScriptCache();
    const cur = Number(cache.get(key) || '0');
    if (cur >= limit) return true;
    cache.put(key, String(cur + 1), seconds);
  } catch (e) { /* cache optional */ }
  return false;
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
  // Anti-bot honeypot & minimum fill time check
  if (data && String(data.hp || '').trim() !== '') return { ok: false, message: 'Submission rejected.' };
  if (data && Number(data.elapsedMs || 0) < 1500) return { ok: false, message: 'Please wait a moment before submitting.' };

  const name = String((data && data.name) || '').trim().slice(0, 120);
  const email = String((data && data.email) || '').trim().toLowerCase().slice(0, 160);
  const company = String((data && data.company) || '').trim().slice(0, 120);
  const revit = String((data && data.revit) || '').trim().slice(0, 60);
  const note = String((data && data.note) || '').trim().slice(0, 300);

  if (!name) return { ok: false, message: 'Please enter your full name.' };
  if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) return { ok: false, message: 'Please enter a valid email address.' };
  if (isRateLimited('reg_' + email, 3, 600) || isRateLimited('reg_global', 40, 300)) {
    return { ok: false, message: 'Too many requests. Please try again in a few minutes.' };
  }

  const lock = LockService.getScriptLock();
  lock.waitLock(10000);
  try {
    const ss = SpreadsheetApp.getActiveSpreadsheet();
    const sh = getOrCreateSheet();
    const row = findRowByEmail(sh, email);

    if (row > 0) {
      const st = isApprovedRow(sh, row);
      if (st.ok) {
        return {
          ok: true,
          alreadyApproved: true,
          expires: st.expires,
          downloadUrl: DOWNLOAD_URL,
          message: 'Your email (' + email + ') is already active' + (st.expires ? ' until ' + st.expires : '') + '! Download FamilyForge below, install it, and sign in inside Revit.'
        };
      }
      sh.getRange(row, 6).setValue(new Date());
      return {
        ok: false,
        expired: !!st.expired,
        message: st.reason
      };
    }

    const details = [
      name + (company ? ' (' + company + ')' : ''),
      revit ? 'Revit ' + revit : '',
      note
    ].filter(Boolean).join(' · ');

    if (AUTO_APPROVE) {
      const expDate = new Date(Date.now() + AUTO_APPROVE_DAYS * 86400000);
      const expStr = Utilities.formatDate(expDate, Session.getScriptTimeZone(), 'yyyy-MM-dd');
      sh.appendRow([safeCell(email), true, expStr, '', '', new Date(), safeCell('Auto-approved (' + AUTO_APPROVE_DAYS + 'd): ' + details), '', '', '', 0]);

      try {
        const adminEmail = Session.getEffectiveUser().getEmail() || CONTACT_EMAIL;
        if (adminEmail) {
          MailApp.sendEmail({
            to: adminEmail,
            name: 'FamilyForge',
            subject: 'FamilyForge new ' + AUTO_APPROVE_DAYS + '-day user: ' + name + ' (' + email + ')',
            body: 'A new user activated a ' + AUTO_APPROVE_DAYS + '-day trial of FamilyForge:\n\n' +
                  'Name: ' + name + '\n' +
                  'Email: ' + email + '\n' +
                  'Company / Firm: ' + (company || '-') + '\n' +
                  'Revit Version(s): ' + (revit || '-') + '\n' +
                  'Note: ' + (note || '-') + '\n' +
                  'Expires: ' + expStr + '\n\n' +
                  'Manage users in your Google Sheet:\n' + ss.getUrl()
          });
        }
      } catch (mailErr) { /* sheet row is saved even if mail quota is hit */ }

      return {
        ok: true,
        autoApproved: true,
        expires: expStr,
        downloadUrl: DOWNLOAD_URL,
        message: 'Your ' + AUTO_APPROVE_DAYS + '-day access for ' + email + ' is active now (until ' + expStr + ')! Download the installer below and sign in inside Revit. After ' + AUTO_APPROVE_DAYS + ' days, contact ' + CONTACT_EMAIL + ' to extend access.'
      };
    }

    sh.appendRow([safeCell(email), false, '', '', '', new Date(), safeCell('Registered: ' + details), '', '', '', 0]);

    try {
      const adminEmail = Session.getEffectiveUser().getEmail();
      if (adminEmail) {
        MailApp.sendEmail({
          to: adminEmail,
          name: 'FamilyForge',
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
      downloadUrl: DOWNLOAD_URL,
      message: 'Request submitted for ' + email + '! Download the installer below — once the admin approves your email, you can sign in inside Revit.'
    };
  } catch (err) {
    return { ok: false, message: String(err) };
  } finally {
    lock.releaseLock();
  }
}

// ------------------------------------------------------------------ Revit Add-in API (POST)

function doPost(e) {
  let body = {};
  try {
    body = JSON.parse((e && e.postData && e.postData.contents) || '{}');
  } catch (parseErr) {
    return jsonOut({ ok: false, message: 'Invalid request body.' });
  }
  if (String(body.action || '').trim() === 'register') {
    return jsonOut(registerUser(body));
  }

  const lock = LockService.getScriptLock();
  lock.waitLock(10000);
  try {
    if (String(body.appKey || '') !== APP_KEY) return jsonOut({ ok: false, message: 'Unauthorized client.' });

    const action = String(body.action || '').trim();
    const deviceId = String(body.deviceId || '').trim().slice(0, 128);
    const deviceName = String(body.deviceName || '').trim().slice(0, 80);

    if (action === 'reportIssue') {
      const rawEmail = String(body.email || '').trim().toLowerCase().slice(0, 160);
      const hasValidEmail = /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(rawEmail);
      const rateKey = 'issue_' + (hasValidEmail ? rawEmail : (deviceId || 'anon'));
      if (isRateLimited(rateKey, 5, 600) || isRateLimited('issue_global', 60, 600)) {
        return jsonOut({ ok: false, message: 'Too many reports sent recently. Please wait a few minutes or email ' + CONTACT_EMAIL + ' directly.' });
      }
      const appVersion = String(body.appVersion || '').trim().slice(0, 40);
      const revitVersion = String(body.revitVersion || '').trim().slice(0, 40);
      const provider = String(body.provider || '').trim().slice(0, 80);
      const model = String(body.model || '').trim().slice(0, 120);
      const errorSummary = String(body.errorSummary || '').trim().slice(0, 2000);
      const userNote = String(body.userNote || '').trim().slice(0, 2000);
      const diagnostics = String(body.diagnostics || '').trim().slice(0, 35000);

      const devDisplay = (deviceName || '') + (deviceId ? ' (' + deviceId.slice(0, 8) + ')' : '');
      const provDisplay = provider + (model ? ' / ' + model : '');
      const issueSh = getOrCreateIssuesSheet();
      issueSh.appendRow([
        new Date(),
        safeCell(rawEmail || 'anonymous'),
        safeCell(devDisplay),
        safeCell(appVersion),
        safeCell(revitVersion),
        safeCell(provDisplay),
        safeCell(errorSummary),
        safeCell(userNote),
        safeCell(diagnostics)
      ]);

      try {
        const ss = SpreadsheetApp.getActiveSpreadsheet();
        const adminEmail = Session.getEffectiveUser().getEmail() || CONTACT_EMAIL;
        if (adminEmail) {
          const subjBase = (errorSummary || userNote || 'User report').replace(/[\r\n]+/g, ' ').slice(0, 90);
          const mailOpts = {
            to: adminEmail,
            name: 'FamilyForge',
            subject: '[FamilyForge Issue] ' + subjBase,
            body: 'FamilyForge issue report received:\n\n' +
                  'Email: ' + (rawEmail || 'Not signed in') + '\n' +
                  'Device: ' + (devDisplay || '-') + '\n' +
                  'App Version: ' + (appVersion || '-') + '\n' +
                  'Revit Version: ' + (revitVersion || '-') + '\n' +
                  'AI Provider / Model: ' + (provDisplay || '-') + '\n\n' +
                  'User Note:\n' + (userNote || '-') + '\n\n' +
                  'Error Summary:\n' + (errorSummary || '-') + '\n\n' +
                  'Diagnostics:\n' + (diagnostics ? diagnostics.slice(0, 20000) : '-') + '\n\n' +
                  'View all reports in the Issues tab:\n' + ss.getUrl()
          };
          if (hasValidEmail) mailOpts.replyTo = rawEmail;
          MailApp.sendEmail(mailOpts);
        }
      } catch (mailErr) { /* sheet row is saved even if mail quota is hit */ }

      return jsonOut({ ok: true, message: 'Issue report sent to ' + CONTACT_EMAIL + '. Thank you!' });
    }

    const email = String(body.email || '').trim().toLowerCase();
    const sessionToken = String(body.sessionToken || '').trim().slice(0, 128);

    if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) return jsonOut({ ok: false, message: 'Enter a valid email address.' });

    const sh = getOrCreateSheet();
    const row = findRowByEmail(sh, email);

    if (action === 'requestCode') {
      if (isRateLimited('otp_' + email, 5, 600)) {
        return jsonOut({ ok: false, message: 'Too many code requests. Please wait a few minutes.' });
      }
      if (row < 0) {
        if (AUTO_APPROVE) {
          return jsonOut({ ok: false, message: 'Email not registered yet. Get an instant 30-day trial at https://neo007-black.github.io/FamilyForge-Download/ or contact ' + CONTACT_EMAIL + '.' });
        }
        sh.appendRow([safeCell(email), false, '', '', '', new Date(), 'Requested access', '', '', '', 0]);
        return jsonOut({ ok: false, message: 'Access request recorded. Ask the admin to approve your email in the sheet.' });
      }
      const st = isApprovedRow(sh, row);
      if (!st.ok) return jsonOut({ ok: false, message: st.reason });

      const code = String(Math.floor(100000 + Math.random() * 900000));
      const exp = new Date(Date.now() + CODE_TTL_MINUTES * 60 * 1000);
      sh.getRange(row, 4).setValue(code);
      sh.getRange(row, 5).setValue(exp);
      sh.getRange(row, 11).setValue(0);
      MailApp.sendEmail({
        to: email,
        name: 'FamilyForge',
        subject: 'FamilyForge verification code: ' + code,
        body: 'Your FamilyForge sign-in code is: ' + code +
              (deviceName ? '\nDevice: ' + deviceName : '') +
              '\n\nNote: Signing in on a new device automatically signs out any other device using this email.\nThis code expires in ' + CODE_TTL_MINUTES + ' minutes.'
      });
      return jsonOut({ ok: true, message: 'Verification code sent to ' + email + '.' });
    }

    if (action === 'verifyCode') {
      if (row < 0) return jsonOut({ ok: false, message: 'Email not found.' });
      const st = isApprovedRow(sh, row);
      if (!st.ok) return jsonOut({ ok: false, message: st.reason });
      if (!deviceId) return jsonOut({ ok: false, message: 'Missing device identifier.' });

      const code = String(body.code || '').trim();
      const savedCode = String(sh.getRange(row, 4).getValue() || '').trim();
      const savedExp = sh.getRange(row, 5).getValue();
      const fails = Number(sh.getRange(row, 11).getValue() || 0);

      if (fails >= MAX_CODE_ATTEMPTS) {
        sh.getRange(row, 4).setValue('');
        sh.getRange(row, 5).setValue('');
        return jsonOut({ ok: false, message: 'Too many wrong attempts. Request a new code.' });
      }
      if (!savedCode || code !== savedCode) {
        sh.getRange(row, 11).setValue(fails + 1);
        return jsonOut({ ok: false, message: 'Invalid verification code.' });
      }
      if (savedExp instanceof Date && new Date() > savedExp) return jsonOut({ ok: false, message: 'Code expired. Request a new code.' });

      // Single-device lock: overwrite active DeviceId + SessionToken so any previous PC is signed out.
      const newToken = Utilities.getUuid().replace(/-/g, '');
      sh.getRange(row, 4).setValue('');
      sh.getRange(row, 5).setValue('');
      sh.getRange(row, 6).setValue(new Date());
      sh.getRange(row, 8).setValue(safeCell(deviceId));
      sh.getRange(row, 9).setValue(safeCell(deviceName || 'Windows PC'));
      sh.getRange(row, 10).setValue(newToken);
      sh.getRange(row, 11).setValue(0);

      return jsonOut({ ok: true, email: email, expires: st.expires, sessionToken: newToken, message: 'Signed in.' });
    }

    if (action === 'check') {
      if (row < 0) return jsonOut({ ok: false, message: 'Email is no longer on the approved list.' });
      const st = isApprovedRow(sh, row);
      if (!st.ok) return jsonOut({ ok: false, message: st.reason });

      const activeDevice = String(sh.getRange(row, 8).getValue() || '').trim();
      const activeName = String(sh.getRange(row, 9).getValue() || '').trim();
      const activeToken = String(sh.getRange(row, 10).getValue() || '').trim();

      if (!activeDevice || !activeToken) {
        return jsonOut({ ok: false, message: 'Session ended. Please sign in again.' });
      }
      if (deviceId !== activeDevice || sessionToken !== activeToken) {
        return jsonOut({
          ok: false,
          message: 'Signed out: this email is active on another device' + (activeName ? ' (' + activeName + ')' : '') + '. Only one device can be signed in at a time.'
        });
      }

      sh.getRange(row, 6).setValue(new Date());
      return jsonOut({ ok: true, email: email, expires: st.expires });
    }

    if (action === 'signOut') {
      if (row > 0) {
        const activeToken = String(sh.getRange(row, 10).getValue() || '').trim();
        if (sessionToken && sessionToken === activeToken) {
          sh.getRange(row, 8).setValue('');
          sh.getRange(row, 9).setValue('');
          sh.getRange(row, 10).setValue('');
        }
      }
      return jsonOut({ ok: true });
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
  .hp { position: absolute; left: -9999px; width: 1px; height: 1px; opacity: 0; }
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
  .dl-box { margin-top: 12px; display: none; }
  .dl-box.show { display: block; }
  .dl-btn {
    display: block; text-align: center; text-decoration: none; padding: 11px 16px; border-radius: 10px;
    border: 1px solid var(--gold); color: var(--gold2); background: rgba(201,169,110,0.12); font-weight: 600; font-size: 13.5px;
  }
  .dl-btn:hover { background: rgba(201,169,110,0.22); }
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
        <div class="sub">AI Family Creator for Autodesk Revit 2018–2026</div>
      </div>
    </div>
    <h1>Start 30-Day Trial</h1>
    <p class="lead">Register your email for instant 30-day access to FamilyForge (one active device at a time inside Revit). After 30 days, contact tyrotechsupport@gmail.com to renew.</p>

    <form id="regForm">
      <input id="hpWebsite" class="hp" tabindex="-1" autocomplete="off" aria-hidden="true">
      <label class="lbl" for="name">Full name *</label>
      <input id="name" required maxlength="120" placeholder="e.g. Kyaw Thu">

      <label class="lbl" for="email">Email address *</label>
      <input id="email" type="email" required maxlength="160" placeholder="name@company.com">

      <label class="lbl" for="company">Company / Firm</label>
      <input id="company" maxlength="120" placeholder="e.g. Studio / BIM Team">

      <label class="lbl">Revit version(s)</label>
      <div class="chips">
        <label class="chip"><input type="checkbox" name="revit" value="2018">2018</label>
        <label class="chip"><input type="checkbox" name="revit" value="2019">2019</label>
        <label class="chip"><input type="checkbox" name="revit" value="2020">2020</label>
        <label class="chip"><input type="checkbox" name="revit" value="2021">2021</label>
        <label class="chip"><input type="checkbox" name="revit" value="2022">2022</label>
        <label class="chip"><input type="checkbox" name="revit" value="2023">2023</label>
        <label class="chip"><input type="checkbox" name="revit" value="2024">2024</label>
        <label class="chip"><input type="checkbox" name="revit" value="2025" checked>2025</label>
        <label class="chip"><input type="checkbox" name="revit" value="2026">2026</label>
      </div>

      <label class="lbl" for="note">Note (optional)</label>
      <textarea id="note" rows="2" maxlength="300" placeholder="Role or project note"></textarea>

      <button class="btn" id="submitBtn" type="submit">Activate 30-Day Access</button>
    </form>
    <div class="msg" id="msg"></div>
    <div class="dl-box" id="dlBox">
      <a class="dl-btn" id="dlLink" href="#" target="_blank" rel="noopener">Download Latest Installer (FamilyForge-Setup.exe)</a>
    </div>
    <div class="foot">FamilyForge · 30-day instant trial · Support: tyrotechsupport@gmail.com · Created by TYRO</div>
  </div>

<script>
  const openedAt = Date.now();
  const form = document.getElementById('regForm');
  const btn = document.getElementById('submitBtn');
  const msg = document.getElementById('msg');
  form.addEventListener('submit', e => {
    e.preventDefault();
    const revit = Array.from(document.querySelectorAll('input[name=revit]:checked')).map(x => x.value).join(', ');
    btn.disabled = true; btn.textContent = 'Submitting...';
    msg.className = 'msg'; msg.textContent = '';
    const payload = {
      hp: document.getElementById('hpWebsite').value,
      elapsedMs: Date.now() - openedAt,
      name: document.getElementById('name').value,
      email: document.getElementById('email').value,
      company: document.getElementById('company').value,
      revit,
      note: document.getElementById('note').value
    };
    google.script.run
      .withSuccessHandler(res => {
        btn.disabled = false; btn.textContent = 'Activate 30-Day Access';
        msg.className = 'msg ' + (res && res.ok ? 'ok' : 'err');
        msg.textContent = (res && res.message) || 'Done.';
        const dlBox = document.getElementById('dlBox');
        if (res && res.ok && res.downloadUrl) {
          document.getElementById('dlLink').href = res.downloadUrl;
          dlBox.classList.add('show');
        } else {
          dlBox.classList.remove('show');
        }
        if (res && res.ok && !res.alreadyApproved) form.reset();
      })
      .withFailureHandler(err => {
        btn.disabled = false; btn.textContent = 'Activate 30-Day Access';
        msg.className = 'msg err';
        msg.textContent = (err && err.message) || String(err);
      })
      .registerUser(payload);
  });
</script>
</body>
</html>`;

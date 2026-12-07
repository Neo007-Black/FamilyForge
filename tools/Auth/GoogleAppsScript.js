// FamilyForge — Google Apps Script for Email Sign-In & Admin Approval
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

function doPost(e) {
  const lock = LockService.getScriptLock();
  lock.waitLock(10000);
  try {
    const body = JSON.parse((e && e.postData && e.postData.contents) || '{}');
    const action = String(body.action || '').trim();
    const email = String(body.email || '').trim().toLowerCase();
    if (!email || email.indexOf('@') < 1) return jsonOut({ ok: false, message: 'Enter a valid email address.' });

    const sh = getOrCreateSheet();
    let row = findRowByEmail(sh, email);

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

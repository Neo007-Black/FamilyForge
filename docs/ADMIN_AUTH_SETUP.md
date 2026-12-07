# FamilyForge — Free Google Sheets Email Sign-In Setup

Use a free Google Sheet + Google Apps Script to control which users can run FamilyForge.

## 1. Create the Google Sheet & Apps Script
1. Go to [Google Sheets](https://sheets.google.com) and create a new spreadsheet (e.g. **FamilyForge Users**).
2. Click **Extensions → Apps Script**.
3. Delete the placeholder code and paste the contents of [`tools/Auth/GoogleAppsScript.js`](../tools/Auth/GoogleAppsScript.js).
4. Click **Save**, then **Deploy → New deployment**:
   - Type: **Web app**
   - Execute as: **Me**
   - Who has access: **Anyone**
5. Click **Deploy**, authorize the script (it asks permission to read/write the Sheet and send verification emails via `MailApp`), and copy the **Web app URL** (`https://script.google.com/macros/s/.../exec`).

## 2. Connect the URL to FamilyForge Before Building `.exe`
Set your Web app URL in `src/FamilyForge.Core/Settings/EmailAccess.cs` (`DefaultEndpoint`), or pass it when building:
```powershell
.\make-installer.ps1 -AuthEndpoint "https://script.google.com/macros/s/YOUR_ID/exec"
```
When `DefaultEndpoint` is empty, FamilyForge runs in local/open mode (no sign-in gate). Once set, every distributed user must sign in with an approved email + 6-digit verification code.

## 3. Approving & Revoking Users
The script creates a **`Users`** tab automatically with columns:
`Email | Approved | Expires | Code | CodeExpires | LastSeen | Note`

- When a new user tries to sign in, their email is automatically added with `Approved = FALSE` and `Note = Requested access`.
- Set **`Approved`** to **`TRUE`** (and optionally **`Expires`** like `2027-12-31`) to grant access.
- Set **`Approved`** to **`FALSE`** at any time to revoke access.

# Use FamilyForge with your Claude login

FamilyForge can use your Claude account (the one you sign in with in the Claude desktop app), so you don't need an API key. It does this through Claude Code, the terminal version of Claude, signed in with that same account.

## What you need

- A **paid Claude plan**: Pro, Max, Team or Enterprise. The free plan doesn't include Claude Code.
- Windows 10 or 11 with an internet connection.
- **Git for Windows** (https://git-scm.com/download/win). Install it with the default options first.

## Steps

### 1. Install Claude Code

Open **PowerShell** and run:

```powershell
irm https://claude.ai/install.ps1 | iex
```

Close PowerShell when it finishes.

### 2. Sign in with your Claude account

Open a new PowerShell window and type:

```powershell
claude
```

A browser window opens. Choose **Claude account with subscription** and sign in with the **same account you use in the Claude desktop app**. When the terminal says you're signed in, type `/exit` to close it.

You only do this once.

### 3. Connect FamilyForge

1. In Revit, open **FamilyForge → Settings**.
2. Under **Provider**, choose **Claude Code**.
3. Pick a model: **opus** (most accurate), **sonnet** (faster) or **haiku** (fastest).
4. Click **Check sign-in**. It should answer *"Claude Code answered in … s"*.

That's it. **Generate**, **Update**, **Refine** and the AI review now use your Claude plan.

## If something goes wrong

| What you see | What to do |
|---|---|
| *Claude Code was not found* | Paste `%USERPROFILE%\.local\bin\claude.exe` into **claude.exe path** in Settings, or repeat step 1 |
| *… run 'claude' once and sign in* | Your sign-in expired. Repeat step 2 |
| The browser shows an upgrade page | Your account is on the free plan. Upgrade, then repeat step 2 |
| A message about usage limits | You've used your plan's allowance for now. Wait, or switch to a smaller model |
| It signs in with the wrong account | Run `claude`, type `/login`, and choose the right account |

## Good to know

- Usage comes out of the same allowance as your normal Claude chats.
- Claude only reads the reference images you attach. It can't change any files on your computer.
- Images are sent through your own sign-in and deleted from your PC after each request.

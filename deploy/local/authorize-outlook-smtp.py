#!/usr/bin/env python3
"""Authorize the local Justina stack to send through an Outlook.com mailbox."""

from __future__ import annotations

import json
import os
import re
import stat
import sys
import time
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import Request, urlopen


AUTHORITY = "https://login.microsoftonline.com/consumers/oauth2/v2.0"
SCOPE = "https://outlook.office.com/SMTP.Send offline_access"
APPROVED_SENDER = "controladoria@advgoulart.com.br"
DEFAULT_ACCOUNT = APPROVED_SENDER


def read_setting(env_path: Path, name: str) -> str:
    for line in env_path.read_text(encoding="utf-8").splitlines():
        if line.startswith(f"{name}="):
            return line.split("=", 1)[1]
    return ""


def post_form(url: str, data: dict[str, str]) -> dict[str, object]:
    request = Request(
        url,
        data=urlencode(data).encode("utf-8"),
        headers={"Content-Type": "application/x-www-form-urlencoded"},
        method="POST",
    )
    try:
        with urlopen(request, timeout=30) as response:
            return json.loads(response.read().decode("utf-8"))
    except HTTPError as error:
        try:
            payload = json.loads(error.read().decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            payload = {}
        payload["_http_status"] = error.code
        return payload


def update_env(env_path: Path, updates: dict[str, str]) -> None:
    lines = env_path.read_text(encoding="utf-8").splitlines()
    written: set[str] = set()
    result: list[str] = []

    for line in lines:
        key = line.split("=", 1)[0] if "=" in line else ""
        if key in updates:
            result.append(f"{key}={updates[key]}")
            written.add(key)
        else:
            result.append(line)

    for key, value in updates.items():
        if key not in written:
            result.append(f"{key}={value}")

    env_path.write_text("\n".join(result) + "\n", encoding="utf-8")
    os.chmod(env_path, stat.S_IRUSR | stat.S_IWUSR)


def get_required_text(prompt: str) -> str:
    value = input(prompt).strip()
    if not value:
        raise ValueError("A value is required to continue.")
    return value


def authorize(client_id: str) -> str:
    device = post_form(
        f"{AUTHORITY}/devicecode",
        {"client_id": client_id, "scope": SCOPE},
    )
    if "device_code" not in device:
        error = str(device.get("error", "unknown_error"))
        raise RuntimeError(f"Microsoft device authorization failed ({error}).")

    print("\nComplete Microsoft sign-in to authorize SMTP sending:")
    print(str(device.get("message", "Open the verification URL and enter the displayed code.")))
    interval = max(1, int(device.get("interval", 5)))
    expires_at = time.monotonic() + int(device.get("expires_in", 900))

    while time.monotonic() < expires_at:
        time.sleep(interval)
        token = post_form(
            f"{AUTHORITY}/token",
            {
                "client_id": client_id,
                "grant_type": "urn:ietf:params:oauth:grant-type:device_code",
                "device_code": str(device["device_code"]),
            },
        )
        refresh_token = token.get("refresh_token")
        if isinstance(refresh_token, str) and refresh_token:
            returned_scope = str(token.get("scope", "")).lower()
            if "smtp.send" not in returned_scope:
                raise RuntimeError("Microsoft did not grant the SMTP.Send permission.")
            return refresh_token

        error = token.get("error")
        if error == "authorization_pending":
            continue
        if error == "slow_down":
            interval += 5
            continue
        raise RuntimeError(f"Microsoft sign-in did not complete ({error or 'unknown_error'}).")

    raise TimeoutError("The Microsoft sign-in code expired. Run this script again to start a new sign-in.")


def main() -> int:
    env_path = Path(__file__).resolve().with_name(".env.dev")
    if not env_path.is_file():
        print("Missing deploy/local/.env.dev. Run `sh deploy/local/prepare-env.sh dev` first.", file=sys.stderr)
        return 1

    configured_client_id = read_setting(env_path, "MAIL_OAUTH_CLIENT_ID")
    if configured_client_id:
        use_existing = input("Use the app Client ID already in .env.dev? [Y/n] ").strip().lower()
        client_id = configured_client_id if use_existing in ("", "y", "yes", "s", "sim") else get_required_text("Application (client) ID: ")
    else:
        client_id = get_required_text("Application (client) ID from Microsoft Entra: ")

    current_account = read_setting(env_path, "MAIL_USERNAME") or DEFAULT_ACCOUNT
    account = input(f"Outlook SMTP authentication account [{current_account}]: ").strip() or current_account
    if not re.fullmatch(r"[^\s@]+@[^\s@]+\.[^\s@]+", account):
        print("Enter a valid email address for the Outlook SMTP account.", file=sys.stderr)
        return 1

    try:
        refresh_token = authorize(client_id)
        update_env(
            env_path,
            {
                "MAIL_HOST": "smtp-mail.outlook.com",
                "MAIL_PORT": "587",
                "MAIL_USE_SSL": "true",
                "MAIL_AUTHENTICATION": "OAuth2",
                "MAIL_USERNAME": account,
                "MAIL_PASSWORD": "",
                "MAIL_OAUTH_CLIENT_ID": client_id,
                "MAIL_OAUTH_REFRESH_TOKEN": refresh_token,
                "MAIL_FROM": APPROVED_SENDER,
            },
        )
    except (HTTPError, URLError, TimeoutError, ValueError, RuntimeError, json.JSONDecodeError) as error:
        print(f"Outlook SMTP authorization was not saved: {error}", file=sys.stderr)
        return 1

    print("\nOutlook SMTP settings saved to deploy/local/.env.dev (permissions set to 600).")
    print("Recreate the API and worker containers using the command in deploy/local/README.md.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

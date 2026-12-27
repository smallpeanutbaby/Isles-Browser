"""Stdlib-only loopback client for Isles Browser Automation HTTP API (127.0.0.1 + Bearer)."""

from __future__ import annotations

import json
import math
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path
from typing import Any


class IslesApiError(RuntimeError):
    """Raised when the local Automation API returns a non-2xx status, or would for lack of an admin token (403)."""

    def __init__(self, message: str, status: int, payload: Any = None) -> None:
        super().__init__(message)
        self.status = status
        self.payload = payload


def resolve_default_data_directory(override_dir: str | None = None) -> Path:
    """Resolve the platform-default Isles Browser local data directory."""
    if override_dir and override_dir.strip():
        return Path(override_dir.strip()).expanduser().resolve()
    if sys.platform == "win32":
        local_app_data = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
        return Path(local_app_data) / "IslesBrowser"
    if sys.platform == "darwin":
        return Path.home() / "Library" / "Application Support" / "IslesBrowser"
    xdg = os.environ.get("XDG_DATA_HOME", "").strip()
    base = Path(xdg) if xdg else (Path.home() / ".local" / "share")
    return base / "isles-browser"


def read_discovery_file(
    *,
    data_dir: str | None = None,
    discovery_file: str | None = None,
) -> dict[str, Any]:
    """Read and parse `automation-api.json` written by a running Isles Browser host."""
    target = Path(discovery_file).expanduser().resolve() if discovery_file else (
        resolve_default_data_directory(data_dir) / "automation-api.json"
    )
    data = json.loads(target.read_text(encoding="utf-8"))
    if not isinstance(data, dict) or not isinstance(data.get("baseUrl"), str) or not isinstance(data.get("token"), str):
        raise ValueError(f"Invalid Isles Browser discovery file: {target}")
    return data


class IslesClient:
    """Zero-dependency HTTP client for Isles Browser's loopback Automation HTTP API.

    Session operations obtain a short-lived, profile-bound capability token automatically.
    `evaluate`, `send_cdp`, `export_cookies` and `import_cookies` are admin-only and also need `admin_token`,
    which `discover` reads from the discovery file. Clients created from the ISLES_API_URL / ISLES_API_TOKEN
    variables of `isles run` have no admin token, so these calls raise before anything is sent.
    """

    def __init__(self, base_url: str, token: str, timeout: float = 40.0, *, admin_token: str | None = None) -> None:
        parsed = urllib.parse.urlparse(base_url.strip().rstrip("/"))
        if parsed.scheme != "http" or parsed.hostname != "127.0.0.1" or parsed.port is None:
            raise ValueError("IslesClient only accepts loopback http://127.0.0.1:<port> endpoints.")
        if not token or not token.strip():
            raise ValueError("Bearer token is required.")
        self.base_url = f"http://127.0.0.1:{parsed.port}"
        self.token = token
        self.admin_token = admin_token.strip() if admin_token and admin_token.strip() else None
        self.connection_nonce = uuid.uuid4().hex
        self.timeout = timeout
        # Explicitly disable system HTTP/HTTPS proxies so loopback traffic never leaks to an upstream proxy.
        self._opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    @classmethod
    def discover(
        cls,
        *,
        data_dir: str | None = None,
        discovery_file: str | None = None,
        timeout: float = 40.0,
    ) -> IslesClient:
        """Auto-discover a running Isles Browser daemon/desktop API host."""
        if not data_dir and not discovery_file and os.environ.get("ISLES_API_URL") and os.environ.get("ISLES_API_TOKEN"):
            return cls(os.environ["ISLES_API_URL"], os.environ["ISLES_API_TOKEN"], timeout=timeout)
        info = read_discovery_file(data_dir=data_dir, discovery_file=discovery_file)
        return cls(info["baseUrl"], info["token"], timeout=timeout, admin_token=info.get("adminToken"))

    def request(
        self,
        method: str,
        route: str,
        body: Any = None,
        *,
        content_type: str = "application/json",
        extra_headers: dict[str, str] | None = None,
        extra_seconds: float = 0.0,
    ) -> Any:
        """Send a Bearer-authenticated request to the local API and decode JSON response.

        ``extra_seconds`` extends the client timeout for calls that the server itself allows to run longer.
        """
        headers = {"Authorization": f"Bearer {self.token}", **(extra_headers or {})}
        data: bytes | None = None
        if body is not None:
            headers["Content-Type"] = content_type
            raw = json.dumps(body) if content_type == "application/json" else str(body)
            data = raw.encode("utf-8")

        req = urllib.request.Request(f"{self.base_url}{route}", data=data, headers=headers, method=method)
        try:
            with self._opener.open(req, timeout=self.timeout + extra_seconds) as resp:
                text = resp.read().decode("utf-8")
                return json.loads(text) if text else None
        except urllib.error.HTTPError as exc:
            raw_err = exc.read().decode("utf-8", errors="replace")
            payload: Any = None
            message = f"Isles API {method} {route} failed with HTTP {exc.code}"
            if raw_err:
                try:
                    payload = json.loads(raw_err)
                    if isinstance(payload, dict) and isinstance(payload.get("error"), str):
                        message = payload["error"]
                except json.JSONDecodeError:
                    payload = {"raw": raw_err}
            raise IslesApiError(message, exc.code, payload) from exc

    def issue_capability(
        self,
        profile_id: str,
        *,
        max_tier: str = "tier1",
        interactive_authorized: bool = False,
    ) -> dict[str, Any]:
        """Issue a short-lived capability token bound to this client and one profile."""
        headers = {"X-Isles-Connection-Nonce": self.connection_nonce}
        if interactive_authorized or max_tier == "tier3":
            if not self.admin_token:
                raise IslesApiError(
                    "This call is admin-only (evaluate, send_cdp, export_cookies, import_cookies and sync Evaluate) "
                    "and this client has no admin token. Create it with IslesClient.discover(data_dir=...) "
                    "or pass admin_token.",
                    403,
                )
            headers["X-Isles-Admin-Token"] = self.admin_token
        return self.request(
            "POST",
            "/api/v1/capabilities/issue",
            {
                "profileId": profile_id,
                "audience": "api",
                "maxTier": max_tier,
                "interactiveAuthorized": interactive_authorized,
                "ttlSeconds": 30,
            },
            extra_headers=headers,
        )

    def _session_request(
        self,
        method: str,
        profile_id: str,
        action: str,
        body: Any = None,
        *,
        admin: bool = False,
        content_type: str = "application/json",
        extra_seconds: float = 0.0,
    ) -> dict[str, Any]:
        """Run one action on a running profile session with a freshly issued capability token."""
        return self._authorized_request(
            method,
            profile_id,
            f"/api/v1/sessions/{urllib.parse.quote(profile_id, safe='')}/{action}",
            body,
            admin=admin,
            content_type=content_type,
            extra_seconds=extra_seconds,
        )

    def _authorized_request(
        self,
        method: str,
        profile_id: str,
        route: str,
        body: Any = None,
        *,
        admin: bool = False,
        content_type: str = "application/json",
        extra_seconds: float = 0.0,
    ) -> dict[str, Any]:
        """Send a request carrying a freshly issued capability token bound to ``profile_id``."""
        capability = self.issue_capability(
            profile_id,
            max_tier="tier3" if admin else "tier1",
            interactive_authorized=admin,
        )
        return self.request(
            method,
            route,
            body,
            content_type=content_type,
            extra_headers={
                "X-Isles-Capability": capability["token"],
                "X-Isles-Connection-Nonce": self.connection_nonce,
            },
            extra_seconds=extra_seconds,
        )

    def get_health(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/health")

    def list_profiles(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/profiles")

    def get_profile(self, profile_id: str) -> dict[str, Any]:
        return self.request("GET", f"/api/v1/profiles/{urllib.parse.quote(profile_id, safe='')}")

    def create_profile(self, payload: dict[str, Any]) -> dict[str, Any]:
        return self.request("POST", "/api/v1/profiles", payload)

    def update_profile(self, profile_id: str, payload: dict[str, Any]) -> dict[str, Any]:
        return self.request("PUT", f"/api/v1/profiles/{urllib.parse.quote(profile_id, safe='')}", payload)

    def delete_profile(self, profile_id: str) -> dict[str, Any]:
        return self.request("DELETE", f"/api/v1/profiles/{urllib.parse.quote(profile_id, safe='')}")

    def clone_profile(self, profile_id: str, *, name: str | None = None, include_proxy: bool = True) -> dict[str, Any]:
        return self.request(
            "POST",
            f"/api/v1/profiles/{urllib.parse.quote(profile_id, safe='')}/clone",
            {"name": name, "includeProxy": include_proxy},
        )

    def bulk_assign_proxy(self, profile_ids: list[str], proxy_id: str | None = None) -> dict[str, Any]:
        return self.request("POST", "/api/v1/profiles/bulk-proxy", {"profileIds": profile_ids, "proxyId": proxy_id})

    def bulk_assign_group(self, profile_ids: list[str], group_name: str | None = None) -> dict[str, Any]:
        return self.request("POST", "/api/v1/profiles/bulk-group", {"profileIds": profile_ids, "groupName": group_name})

    def bulk_assign_extensions(self, profile_ids: list[str], extension_paths: list[str] | None = None) -> dict[str, Any]:
        return self.request("POST", "/api/v1/profiles/bulk-extensions", {"profileIds": profile_ids, "extensionPaths": extension_paths})

    def launch_profile(self, profile_id: str, payload: dict[str, Any] | None = None) -> dict[str, Any]:
        return self.request("POST", f"/api/v1/profiles/{urllib.parse.quote(profile_id, safe='')}/launch", payload or {})

    def stop_profile(self, profile_id: str, expected_session_id: str | None = None) -> dict[str, Any]:
        body = {"expectedSessionId": expected_session_id} if expected_session_id else None
        return self.request("POST", f"/api/v1/profiles/{urllib.parse.quote(profile_id, safe='')}/stop", body)

    def list_proxies(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/proxies")

    def import_proxies(self, lines: str) -> dict[str, Any]:
        return self.request("POST", "/api/v1/proxies/import", {"lines": lines})

    def check_proxy(self, proxy_id: str, lookup_url: str | None = None) -> dict[str, Any]:
        return self.request(
            "POST",
            f"/api/v1/proxies/{urllib.parse.quote(proxy_id, safe='')}/check",
            {"lookupUrl": lookup_url},
        )

    def check_all_proxies(
        self,
        *,
        proxy_ids: list[str] | None = None,
        lookup_url: str | None = None,
        max_concurrency: int = 4,
    ) -> dict[str, Any]:
        count = len(proxy_ids) if proxy_ids else len(self.list_proxies()["proxies"])
        return self.request(
            "POST",
            "/api/v1/proxies/check-all",
            {"proxyIds": proxy_ids, "lookupUrl": lookup_url, "maxConcurrency": max_concurrency},
            # The server allows 10 seconds per proxy and checks `max_concurrency` of them at a time.
            extra_seconds=10.0 * math.ceil(count / min(max(max_concurrency, 1), 16)),
        )

    def list_templates(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/templates")

    def create_template(self, payload: dict[str, Any]) -> dict[str, Any]:
        return self.request("POST", "/api/v1/templates", payload)

    def update_template(self, template_id: str, payload: dict[str, Any]) -> dict[str, Any]:
        return self.request("PUT", f"/api/v1/templates/{urllib.parse.quote(template_id, safe='')}", payload)

    def delete_template(self, template_id: str) -> dict[str, Any]:
        return self.request("DELETE", f"/api/v1/templates/{urllib.parse.quote(template_id, safe='')}")

    def get_hardware_corpus(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/hardware-corpus")

    def list_sessions(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/sessions")

    def stop_all_sessions(self) -> dict[str, Any]:
        return self.request("POST", "/api/v1/sessions/stop-all")

    def arrange_windows(
        self,
        *,
        mode: str = "grid",
        columns: int | None = None,
        profile_ids: list[str] | None = None,
    ) -> dict[str, Any]:
        return self.request(
            "POST",
            "/api/v1/sessions/arrange",
            {"mode": mode, "columns": columns, "profileIds": profile_ids},
        )

    def list_targets(self, profile_id: str) -> dict[str, Any]:
        return self._session_request("GET", profile_id, "targets")

    def export_cookies(self, profile_id: str) -> dict[str, Any]:
        return self._session_request("GET", profile_id, "cookies", admin=True)

    def import_cookies(self, profile_id: str, raw_payload: str) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "cookies",
            raw_payload,
            content_type="text/plain",
            admin=True,
        )

    def navigate(self, profile_id: str, url: str, target_id: str | None = None) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "navigate",
            {"url": url, "targetId": target_id},
        )

    def observe(self, profile_id: str, *, target_id: str | None = None, include_screenshot: bool = False) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "observe",
            {"targetId": target_id, "includeScreenshot": include_screenshot},
        )

    def evaluate(
        self,
        profile_id: str,
        expression: str,
        *,
        target_id: str | None = None,
        await_promise: bool = True,
    ) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "eval",
            {"expression": expression, "targetId": target_id, "awaitPromise": await_promise},
            admin=True,
        )

    def screenshot(self, profile_id: str, *, target_id: str | None = None, full_page: bool = False) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "screenshot",
            {"targetId": target_id, "fullPage": full_page},
        )

    def click(self, profile_id: str, selector: str, target_id: str | None = None) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "click",
            {"selector": selector, "targetId": target_id},
        )

    def type_text(
        self,
        profile_id: str,
        text: str,
        *,
        selector: str | None = None,
        clear_first: bool = False,
        press_enter: bool = False,
        target_id: str | None = None,
    ) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "type",
            {
                "selector": selector,
                "text": text,
                "clearFirst": clear_first,
                "pressEnter": press_enter,
                "targetId": target_id,
            },
        )

    def wait_for(
        self,
        profile_id: str,
        selector: str,
        *,
        timeout_ms: int = 10000,
        visible: bool = True,
        target_id: str | None = None,
    ) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "wait",
            {"selector": selector, "timeoutMs": timeout_ms, "visible": visible, "targetId": target_id},
            extra_seconds=min(max(timeout_ms, 0), 60_000) / 1000,
        )

    def scroll(
        self,
        profile_id: str,
        *,
        delta_x: float = 0.0,
        delta_y: float = 480.0,
        selector: str | None = None,
        target_id: str | None = None,
    ) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "scroll",
            {"deltaX": delta_x, "deltaY": delta_y, "selector": selector, "targetId": target_id},
        )

    def send_cdp(
        self,
        profile_id: str,
        method: str,
        params: dict[str, Any] | None = None,
        *,
        target_id: str | None = None,
        scope: str | None = None,
    ) -> dict[str, Any]:
        return self._session_request(
            "POST",
            profile_id,
            "cdp",
            {"method": method, "params": params, "targetId": target_id, "scope": scope},
            admin=True,
        )

    def get_sync_status(self) -> dict[str, Any]:
        return self.request("GET", "/api/v1/sync")

    def start_sync(
        self,
        master_profile_id: str,
        follower_profile_ids: list[str],
        *,
        jitter_min_ms: int = 20,
        jitter_max_ms: int = 120,
    ) -> dict[str, Any]:
        return self._authorized_request(
            "POST",
            master_profile_id,
            "/api/v1/sync/start",
            {
                "masterProfileId": master_profile_id,
                "followerProfileIds": follower_profile_ids,
                "jitterMinMs": jitter_min_ms,
                "jitterMaxMs": jitter_max_ms,
            },
        )

    def stop_sync(self) -> dict[str, Any]:
        return self.request("POST", "/api/v1/sync/stop")

    def broadcast_sync_action(self, action: dict[str, Any], *, include_master: bool = True) -> dict[str, Any]:
        """Broadcast one action to the active sync group; ``Evaluate`` actions need the local admin token."""
        master_profile_id = self.get_sync_status().get("masterProfileId")
        body = {"action": action, "includeMaster": include_master}
        if not master_profile_id:
            return self.request("POST", "/api/v1/sync/action", body)  # The server explains that no group is active.
        return self._authorized_request(
            "POST",
            master_profile_id,
            "/api/v1/sync/action",
            body,
            admin=str(action.get("kind", "")).lower() == "evaluate",
        )

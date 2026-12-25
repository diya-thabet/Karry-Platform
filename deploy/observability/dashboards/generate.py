#!/usr/bin/env python3
"""Generates Karry's Grafana dashboards (US-P1-OPS-01 AC2) as JSON files next to this script.

Dashboards are code: edit this file, run it, commit both. CI fails if the JSON differs from the generator output
(`--check`), and the local-stack smoke test runs every query against Prometheus.

Metric names are what OpenTelemetry .NET produces after Prometheus OTLP translation (dots → underscores, unit and
`_total` suffixes): verified against the local stack on 2026-10-23.
"""
from __future__ import annotations

import json
import sys
from dataclasses import dataclass
from pathlib import Path

HERE = Path(__file__).resolve().parent
PROM = {"type": "prometheus", "uid": "prometheus"}
API = 'job="karry-api", http_route!~"/health/.*", module=~"$module"'


def target(expr: str, legend: str, ref: str = "A") -> dict:
    return {"datasource": PROM, "expr": expr, "legendFormat": legend, "refId": ref}


@dataclass(frozen=True)
class Panel:
    """A graph: what it shows, and where it stands on the grid (24 columns)."""
    pid: int
    title: str
    description: str
    targets: list[dict]
    unit: str
    x: int
    y: int
    w: int = 12
    h: int = 8
    thresholds: list[tuple[float, str]] | None = None

    def json(self) -> dict:
        steps = [{"color": "green", "value": None}] + [{"color": c, "value": v} for v, c in (self.thresholds or [])]
        return {
            "id": self.pid,
            "type": "timeseries",
            "title": self.title,
            "description": self.description,
            "datasource": PROM,
            "gridPos": {"x": self.x, "y": self.y, "w": self.w, "h": self.h},
            "targets": self.targets,
            "fieldConfig": {
                "defaults": {
                    "unit": self.unit,
                    "thresholds": {"mode": "absolute", "steps": steps},
                    "custom": {"thresholdsStyle": {"mode": "line" if self.thresholds else "off"}},
                },
                "overrides": [],
            },
            "options": {"legend": {"displayMode": "table", "placement": "bottom", "calcs": ["mean", "max"]},
                        "tooltip": {"mode": "multi"}},
        }


def dashboard(named: dict[str, str], panels: list[Panel], templating: list[dict]) -> dict:
    """A dashboard; `named` is its uid, title and description."""
    return {
        **named,
        "tags": ["karry"],
        "editable": False,
        "schemaVersion": 41,
        "time": {"from": "now-1h", "to": "now"},
        "refresh": "30s",
        "timezone": "utc",
        "templating": {"list": templating},
        "panels": [panel.json() for panel in panels],
    }


MODULE_VARIABLE = {
    "name": "module",
    "label": "Module",
    "type": "query",
    "datasource": PROM,
    "query": {"query": 'label_values(http_server_request_duration_seconds_count{job="karry-api"}, module)', "refId": "module"},
    "definition": 'label_values(http_server_request_duration_seconds_count{job="karry-api"}, module)',
    "includeAll": True,
    "multi": True,
    "current": {"text": "All", "value": "$__all"},
    "refresh": 2,
}


def api_red() -> dict:
    rate = f"rate(http_server_request_duration_seconds_count{{{API}}}[$__rate_interval])"
    errors = f'rate(http_server_request_duration_seconds_count{{{API}, http_response_status_code=~"5.."}}[$__rate_interval])'
    buckets = f"rate(http_server_request_duration_seconds_bucket{{{API}}}[$__rate_interval])"
    return dashboard(
        {"uid": "karry-api-red", "title": "Karry · API (RED per module)",
         "description": "Rate, errors and duration of karry-api per module (health probes excluded). Alerts: KarryApiErrorRateHigh, KarryApiLatencyP95High."},
        [
            Panel(1, "Request rate by module", "Requests per second.", [target(f"sum by (module) ({rate})", "{{module}}")], "reqps", 0, 0),
            Panel(2, "Error ratio (5xx) by module", "Share of responses with a 5xx status. Alert above 2 % for 5 min.",
                  [target(f"sum by (module) ({errors}) / sum by (module) ({rate})", "{{module}}")], "percentunit", 12, 0,
                  thresholds=[(0.02, "red")]),
            Panel(3, "p95 latency by module", "95th percentile of request duration. Alert above 1 s for 10 min.",
                  [target(f"histogram_quantile(0.95, sum by (le, module) ({buckets}))", "{{module}}")], "s", 0, 8,
                  thresholds=[(1, "red")]),
            Panel(4, "p95 latency by route (top 10)", "Slowest route templates.",
                  [target(f"topk(10, histogram_quantile(0.95, sum by (le, http_route) ({buckets})))", "{{http_route}}")], "s", 12, 8),
            Panel(5, "Responses by status code", "Requests per second by HTTP status.",
                  [target(f"sum by (http_response_status_code) ({rate})", "{{http_response_status_code}}")], "reqps", 0, 16, w=24),
        ],
        [MODULE_VARIABLE],
    )


def platform() -> dict:
    return dashboard(
        {"uid": "karry-platform", "title": "Karry · Platform (database pool, outbox, runtime)",
         "description": "PostgreSQL connection pool (Npgsql), outbox job lag, ledger anchoring and .NET runtime of karry-api and karry-workers. Alerts: KarryOutboxLagHigh, KarryLedgerAnchoringStale."},
        [
            Panel(1, "DB connections by state", "Npgsql pool: connections in use and idle, against the pool maximum.",
                  [target("sum by (service_name, db_client_connection_state) (db_client_connection_count)", "{{service_name}} {{db_client_connection_state}}"),
                   target("sum by (service_name) (db_client_connection_max)", "{{service_name}} max", "B")], "short", 0, 0),
            Panel(2, "DB command p95 duration", "95th percentile of database operations.",
                  [target("histogram_quantile(0.95, sum by (le, service_name) (rate(db_client_operation_duration_seconds_bucket[$__rate_interval])))", "{{service_name}}")],
                  "s", 12, 0),
            Panel(3, "Outbox lag (oldest pending message)", "Age of the oldest event not yet delivered to its subscribers. Alert above 5 min.",
                  [target("max by (module) (karry_outbox_oldest_pending_age_seconds)", "{{module}}")], "s", 0, 8,
                  thresholds=[(300, "red")]),
            Panel(4, "Outbox messages by outcome", "Messages per second: processed, retried, dead_lettered.",
                  [target("sum by (module, outcome) (rate(karry_outbox_messages_total[$__rate_interval]))", "{{module}} {{outcome}}")], "short", 12, 8),
            Panel(5, "Process CPU", "CPU cores used by each host.",
                  [target("sum by (service_name) (rate(dotnet_process_cpu_time_seconds_total[$__rate_interval]))", "{{service_name}}")], "short", 0, 16),
            Panel(7, "Ledger anchoring: hours since last full success", "WORM anchoring of chain heads (hourly). Alert above 2 h.",
                  [target("(time() - max by (service_name) (karry_ledger_anchor_last_success_seconds)) / 3600", "{{service_name}}")], "h", 0, 24, w=24,
                  thresholds=[(2, "red")]),
            Panel(6, "Working set and GC heap", "Process memory and managed heap after the last collection.",
                  [target("sum by (service_name) (dotnet_process_memory_working_set_bytes)", "{{service_name}} working set"),
                   target("sum by (service_name) (dotnet_gc_last_collection_heap_size_bytes)", "{{service_name}} GC heap", "B")], "bytes", 12, 16),
        ],
        [],
    )


def render() -> dict[str, str]:
    return {f"{d['uid']}.json": json.dumps(d, indent=2) + "\n" for d in (api_red(), platform())}


def main() -> int:
    files = render()
    if "--check" in sys.argv:
        stale = [name for name, text in files.items() if not (HERE / name).exists() or (HERE / name).read_text() != text]
        if stale:
            print(f"Dashboards out of date (run {Path(__file__).name}): {', '.join(stale)}", file=sys.stderr)
            return 1
        print(f"{len(files)} dashboards up to date")
        return 0
    for name, text in files.items():
        (HERE / name).write_text(text)
    print(f"wrote {', '.join(files)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

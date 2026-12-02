#!/usr/bin/env python3
"""End-to-end check of local observability (P1.4 "done when"), run by deploy/docker/smoke-test.sh.

Given the correlation ID of a request already sent to Karry.Host, proves through Grafana (its datasource proxy) that:
the trace is in Tempo with the 4 Karry attributes, RED metrics with a module label are in Prometheus, logs are in
Loki, both Karry dashboards are provisioned and every dashboard query is valid PromQL, and the 5 alert rules are
loaded and healthy. Standard library only.

Usage: verify_stack.py <correlation-id> [--grafana http://127.0.0.1:3000] [--timeout 90]
"""
from __future__ import annotations

import argparse
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

DASHBOARDS = Path(__file__).resolve().parent / "dashboards"
EXPECTED_ALERTS = {
    "KarryApiErrorRateHigh", "KarryApiLatencyP95High", "KarryOutboxLagHigh",
    "KarryDatabaseCpuHigh", "KarryCertificateExpiringSoon", "KarryLedgerAnchoringStale",
}
REQUIRED_SPAN_ATTRIBUTES = {"tenant_id", "module", "route", "user_role"}


def get(url: str) -> dict:
    with urllib.request.urlopen(url, timeout=10) as response:  # noqa: S310 - local Grafana only
        return json.load(response)


def eventually(name: str, probe, timeout: float) -> bool:
    """Retries probe() until it returns a truthy value: telemetry is exported in batches (traces 5 s, metrics 10 s)."""
    deadline = time.monotonic() + timeout
    last_error = ""
    while time.monotonic() < deadline:
        try:
            if probe():
                print(f"PASS  {name}")
                return True
        except (urllib.error.URLError, KeyError, ValueError, TimeoutError) as error:
            last_error = f" ({error})"
        time.sleep(3)
    print(f"FAIL  {name}{last_error}", file=sys.stderr)
    return False


class Stack:
    """The local stack as Grafana proxies it, and the probes of one request's telemetry."""

    def __init__(self, grafana: str, correlation_id: str):
        self.grafana = grafana
        self.proxy = f"{grafana}/api/datasources/proxy/uid"
        self.correlation_id = correlation_id

    def prom(self, query: str) -> dict:
        return get(f"{self.proxy}/prometheus/api/v1/query?" + urllib.parse.urlencode({"query": query}))

    def trace_has_karry_attributes(self) -> bool:
        trace = get(f"{self.proxy}/tempo/api/traces/{self.correlation_id}")
        return any(is_karry_server_span(span) for span in spans(trace))

    def red_metrics_by_module(self) -> bool:
        result = self.prom('sum by (module) (http_server_request_duration_seconds_count{job="karry-api", module="host"})')
        return bool(result["data"]["result"])

    def logs_in_loki(self) -> bool:
        query = urllib.parse.urlencode({"query": '{service_name="karry-api"}', "limit": "1"})
        return bool(get(f"{self.proxy}/loki/loki/api/v1/query_range?{query}")["data"]["result"])

    def dashboards_provisioned(self) -> bool:
        return all(get(f"{self.grafana}/api/dashboards/uid/{path.stem}")["dashboard"]["uid"] == path.stem
                   for path in DASHBOARDS.glob("*.json"))

    def dashboard_queries_valid(self) -> bool:
        for path, panel, query in dashboard_queries():
            if self.prom(query)["status"] != "success":
                raise ValueError(f"{path.name} panel '{panel['title']}': {query}")
        return True

    def alert_rules_loaded(self) -> bool:
        groups = get(f"{self.proxy}/prometheus/api/v1/rules")["data"]["groups"]
        rules = {rule["name"]: rule for group in groups for rule in group["rules"]}
        missing = EXPECTED_ALERTS - rules.keys()
        unhealthy = [name for name in EXPECTED_ALERTS & rules.keys() if rules[name]["health"] not in ("ok", "unknown")]
        if missing or unhealthy:
            raise ValueError(f"missing {sorted(missing)}, unhealthy {unhealthy}")
        return True

    def checks(self) -> list:
        return [
            ("trace of the request in Tempo with tenant_id, module, route, user_role", self.trace_has_karry_attributes),
            ("RED metrics with a module label in Prometheus", self.red_metrics_by_module),
            ("karry-api logs in Loki", self.logs_in_loki),
            ("Karry dashboards provisioned in Grafana", self.dashboards_provisioned),
            ("every dashboard query is valid PromQL", self.dashboard_queries_valid),
            (f"{len(EXPECTED_ALERTS)} alert rules loaded and healthy", self.alert_rules_loaded),
        ]


def spans(trace: dict):
    """Every span of a Tempo trace (OTLP JSON: batches or resourceSpans, then scopeSpans)."""
    for batch in trace.get("batches", trace.get("resourceSpans", [])):
        for scope in batch.get("scopeSpans", []):
            yield from scope["spans"]


def is_karry_server_span(span: dict) -> bool:
    """A server span carrying the 4 Karry attributes."""
    keys = {attribute["key"] for attribute in span.get("attributes", [])}
    return span.get("kind") in ("SPAN_KIND_SERVER", 2) and REQUIRED_SPAN_ATTRIBUTES <= keys


def dashboard_queries():
    """Each dashboard panel query, with Grafana's variables replaced so Prometheus can parse it, dashboard by dashboard."""
    for path in sorted(DASHBOARDS.glob("*.json")):
        for panel in json.loads(path.read_text())["panels"]:
            for target in panel["targets"]:
                yield path, panel, target["expr"].replace("$__rate_interval", "1m").replace("$module", ".*")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("correlation_id")
    parser.add_argument("--grafana", default="http://127.0.0.1:3000")
    parser.add_argument("--timeout", type=float, default=90)
    args = parser.parse_args()
    stack = Stack(args.grafana, args.correlation_id)
    failures = 0
    for name, probe in stack.checks():
        if not eventually(name, probe, args.timeout):
            failures += 1
            diagnose(stack.proxy, stack.prom)
    return 1 if failures else 0


def diagnose(proxy: str, prom) -> None:
    """Where did telemetry stop? The collector's own metrics show what it received and failed to send."""
    queries = {
        "collector accepted": 'sum by (receiver) (otelcol_receiver_accepted_log_records_total)',
        "collector refused": 'sum by (receiver) (otelcol_receiver_refused_log_records_total)',
        "collector sent": 'sum by (exporter) (otelcol_exporter_sent_log_records_total)',
        "collector send failed": 'sum by (exporter) (otelcol_exporter_send_failed_log_records_total)',
    }
    for label, query in queries.items():
        try:
            print(f"  diag {label}: {prom(query)['data']['result']}", file=sys.stderr)
        except (urllib.error.URLError, KeyError, ValueError) as error:
            print(f"  diag {label}: {error}", file=sys.stderr)
    try:
        print(f"  diag loki service_name values: {get(f'{proxy}/loki/loki/api/v1/label/service_name/values')}", file=sys.stderr)
    except (urllib.error.URLError, ValueError) as error:
        print(f"  diag loki labels: {error}", file=sys.stderr)


if __name__ == "__main__":
    sys.exit(main())

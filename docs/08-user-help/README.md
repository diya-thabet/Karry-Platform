---
title: "End-User Help"
area: user-help
tags: [help, user-guide, french, english, training]
source: "created 2026-10-21"
status: baseline
last_updated: 2026-10-21
---

# 08-user-help — End-User Help Articles

> [Docs index](../README.md)

Help articles for Karry customers, one file per task, mirrored in both languages:

```
08-user-help/
├── fr/<role>/<task>.md      e.g. fr/operator/start-a-shift.md
└── en/<role>/<task>.md      e.g. en/operator/start-a-shift.md
```

Rules: same file name in `fr/` and `en/`; written for field users (short sentences, screenshots, numbered steps); created in the same PR as the feature (see [llm_guidelines.md §19](../00-llm/llm_guidelines.md#19-documentation-policy)). Buttons and fields are written in **bold**, exactly as the app shows them: `tools/ci/test_help_articles.py` fails when one is not found, or when an article exists in one language only. Screenshots are still to be added, and the French and English texts are drafts until a user has followed them.

## Articles

| Task | Français | English |
|---|---|---|
| Refuel a machine | [fr](fr/fuel-attendant/refuel-a-machine.md) | [en](en/fuel-attendant/refuel-a-machine.md) |
| Dip a tank | [fr](fr/fuel-attendant/dip-a-tank.md) | [en](en/fuel-attendant/dip-a-tank.md) |
| Receive a delivery | [fr](fr/fuel-attendant/receive-a-delivery.md) | [en](en/fuel-attendant/receive-a-delivery.md) |
| Fuel for another use | [fr](fr/fuel-attendant/fuel-for-other-use.md) | [en](en/fuel-attendant/fuel-for-other-use.md) |
| Weigh a truck | [fr](fr/weighmaster/weigh-a-truck.md) | [en](en/weighmaster/weigh-a-truck.md) |
| Handle an alert in a case | [fr](fr/controller/handle-an-integrity-case.md) | [en](en/controller/handle-an-integrity-case.md) |
| Decide on a ticket reversal | [fr](fr/controller/countersign-a-ticket-reversal.md) | [en](en/controller/countersign-a-ticket-reversal.md) |
| Approve fuel for another use | [fr](fr/site-manager/approve-fuel-for-other-use.md) | [en](en/site-manager/approve-fuel-for-other-use.md) |
| Report a breakdown from the tablet | [fr](fr/operator/report-a-breakdown.md) | [en](en/operator/report-a-breakdown.md) |
| Do a repair and report it from the tablet | [fr](fr/mechanic/do-a-work-order.md) | [en](en/mechanic/do-a-work-order.md) |
| Approve, plan and verify a work order | [fr](fr/maintenance-planner/plan-a-work-order.md) | [en](en/maintenance-planner/plan-a-work-order.md) |
| Record the parts fitted on a machine | [fr](fr/maintenance-planner/fit-a-part.md) | [en](en/maintenance-planner/fit-a-part.md) |
| Order a part before it wears out | [fr](fr/maintenance-planner/order-a-part.md) | [en](en/maintenance-planner/order-a-part.md) |
| Set up a service plan | [fr](fr/maintenance-planner/set-up-a-service-plan.md) | [en](en/maintenance-planner/set-up-a-service-plan.md) |
| Do several jobs in one stop | [fr](fr/maintenance-planner/group-a-stop.md) | [en](en/maintenance-planner/group-a-stop.md) |

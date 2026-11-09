---
type: C# Type
title: GuidFactory
description: GuidFactory.New() is the single place that creates new GUID identifiers.
resource: ../../libs/Xin.Libs.Framework/GuidFactory.cs
tags: [framework, identifiers]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: guid
    resource: ../../libs/Xin.Libs.Framework/GuidFactory.cs
    title: GuidFactory.cs
---

# Definition

`GuidFactory.New()` returns `Guid.NewGuid()`.[^guid]
Domain code calls `GuidFactory.New()` instead of `Guid.NewGuid()`.
[Work item creation](/domain/work-item-mutations.md) uses it for new `WorkItemId` values.

The factory gives one place to change the ID strategy later.
An example change is a sequential version 7 GUID. This is a possible use, not a plan.

[^guid]: GuidFactory.cs

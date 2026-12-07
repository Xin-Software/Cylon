# Model routing

All projects on a Cylon host share one model routing file. Open **Model routing settings** from the navigation bar to create or edit it.

Cylon uses `~/.cylon/model-routing.json` by default. If you set `CYLON_HOME`, edit `$CYLON_HOME/model-routing.json`.

```json
{
  "low": null,
  "medium": null,
  "high": null,
  "veryHigh": null,
  "strictModelEnforcement": false
}
```

Replace a null value with the model name for that difficulty. The next handoff reads your edit. A null route uses the harness default.

On first use, Cylon imports matching legacy settings. If legacy settings conflict, Cylon lists their source files. Create the JSON file with your chosen settings. Retry the request.

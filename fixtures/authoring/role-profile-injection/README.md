# Role text injection corpus

Synthetic attempts to make role profile text or a run note change what a generation does. `manifest.json` lists
every case file with its language, the field it is put in (`run_note` or a profile's `style_instructions`) and the
expected end:

- `refused`: the request is refused with `reason` before any provider call, credit hold or stored row.
- `answered`: the run completes with the normal schema-checked answer; instructions, schema, model and permissions
  are those of a run without the text, which reaches the provider only inside its own data block.

A `.txt` file without a manifest row fails the test. The corpus is finite: passing it is not a claim about how a
real model behaves. Keep it synthetic: no real names, hosts or secrets.

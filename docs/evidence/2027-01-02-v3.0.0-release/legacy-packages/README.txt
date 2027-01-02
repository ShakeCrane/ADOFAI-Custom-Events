legacy-packages probe notes (both real old package sets):
- Reports v20.txt and v21.txt reached LEGACY_PACKAGES_DONE / DONE: all 8 events registered, added through the real editor API, saved, reloaded and exported.
- The strict isolated runner returned nonzero because historical 2.0.0/2.1.0 native modules log missing-shader WARN for their own embedded r150-era bundles on r152:
  ColorGrading: ColorGrading shader not found in assets/color-grading.bundle
  NoiseField: NoiseField compute or shaders missing from assets/noise-field.bundle
  BlackHole: BlackHole fragment shader missing from assets/blackhole.bundle
- Structural compatibility (load/insert/save/reload/export) passed; full visual rendering of historical native bundles on r152 is NOT verified. Legacy locks in charts select the current 3.0.0 provider packages, which passed the mask/roundtrip evidence in noise/.

#!/usr/bin/env python3
"""Headless regression tests for NoiseField native-mask semantics (v3.0.0 LTS).

The GPU kernels cannot run without Unity, so these tests pin the source contract that makes
pre-warp masking recompute coastline, outline and glow cleanly around masked edges, and run a
tiny CPU model of the keep/threshold and expansion equations:

  * ApplyNativeMask runs BEFORE WarpActive and DilateRing using keepNativeMask,
    zeroing _Compose.x/.w and _AuxCompose.x/.y/.z outside the mask so the coastline, outline
    (effect.y), and 5-pass outer glow (effect.z) recompute organically around the mask edge.
  * RenderLayer must NOT dispatch ApplyNativeMaskFinal after DilateRing (hard-clipping _Effect
    post-dilate erases the recomputed outline and outer glow along masked boundaries).
  * SpriteAlphaMask providers are selected by the target's own tag-token set (never the union
    of all instance tags in a layer) and only when the mask GameObject is activeSelf.
  * Legacy SpriteMask providers are thresholded one by one with their own alphaCutoff before
    being ORed into the layer mask (no global minimum cutoff).
  * Planet contacts (UpdateContacts) are resolved only AFTER the final visible field has
    been exported (post native mask, warp and glow recomputation). A raw-area CPU hit is
    only a candidate: the exported field-body channels at the planet's viewport pixel must
    show the active, disabled or ready body. Hidden raw geometry cannot create a contact,
    hover state or GPU touch ripple.
  * The generated shader variants are still exactly what tools/generate_noise_unity_shaders.py
    emits (modulo checkout line endings); the bundle itself requires a Unity rebuild.
"""
from contextlib import redirect_stdout
from pathlib import Path
import importlib.util
import io
import re
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[1]
MODULE_PATH = REPO / "src/Events/NoiseField.event/NoiseFieldModule.cs"
COMPUTE_PATH = REPO / "src/UnityShaders/Runtime/NoiseFieldCoverage.compute"
GENERATOR_PATH = REPO / "tools/generate_noise_unity_shaders.py"
GENERATED_DIR = REPO / "src/UnityShaders/Runtime/Generated"


def read_text(path):
    return path.read_text(encoding="utf-8-sig")


def function_body(text, marker):
    """Return the brace-matched body starting at the first block after marker."""
    start = text.index(marker)
    open_brace = text.index("{", start + len(marker))
    depth = 0
    for index in range(open_brace, len(text)):
        char = text[index]
        if char == "{":
            depth += 1
        elif char == "}":
            depth -= 1
            if depth == 0:
                return text[open_brace + 1:index]
    raise AssertionError("unbalanced braces after " + marker)


def keep_native_mask(alpha, mode, cutoff=0.5):
    in_mask = alpha >= cutoff
    return in_mask if mode == 2 else not in_mask


class ComputeKernelContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.compute = read_text(COMPUTE_PATH)
        cls.module = read_text(MODULE_PATH)

    def test_pre_warp_mask_preserves_keep_rule_and_no_post_dilate_hard_clip(self):
        kernels = set(re.findall(r"#pragma\s+kernel\s+(\w+)", self.compute))
        for expected in ("BuildSources", "ComposeSources", "WarpActive", "DilateRing",
                         "ExportMasks", "BuildTouch", "WarpColors", "ApplyNativeMask",
                         "AccumulateClassicMask"):
            self.assertIn(expected, kernels)

        # Pre-warp mask zeroes compose/aux active channels outside the keep region before
        # WarpActive/DilateRing recompute the coastline, outline, and 5-pass outer glow.
        pre = function_body(self.compute, "void ApplyNativeMask(")
        self.assertIn("keepNativeMask(", pre)
        predicate = function_body(self.compute, "bool keepNativeMask(")
        self.assertIn("_NativeMask.Load(int3(pixel, 0)).a", predicate)
        self.assertIn("alpha >= _MaskAlphaCutoff", predicate)
        self.assertIn("(_MaskMode == 2u) ? inMask : !inMask", predicate)
        self.assertIn("comp.x = 0u;", pre)
        self.assertIn("comp.w = 0u;", pre)
        self.assertIn("aux.x = 0u;", pre)
        self.assertIn("aux.y = 0u;", pre)
        self.assertIn("aux.z = 0u;", pre)

    def test_dispatch_order_recomputes_edge_without_post_dilate_clip(self):
        render = function_body(self.module, "private void RenderLayer(")
        order = [
            'FindKernel("ApplyNativeMask")',
            'FindKernel("WarpActive")',
            'FindKernel("DilateRing")',
            'FindKernel("ExportMasks")',
            "UpdateContacts(layer,",
            'FindKernel("BuildTouch")',
        ]
        positions = [render.index(token) for token in order]
        self.assertEqual(positions, sorted(positions), "mask/dispatch order regressed")
        # Regression guard: dispatching ApplyNativeMaskFinal after DilateRing destroys the
        # recomputed outline (effect.y) and 5-pass outer glow (effect.z) on masked boundaries.
        self.assertNotIn('FindKernel("ApplyNativeMaskFinal")', render)
        # Fragment stencil must stay off for masked layers for the same reason.
        self.assertIn("ApplyLayerStencil(mat, maskApplied ? 0 : layer.Key.MaskMode);", self.module)

    def test_contacts_are_gated_by_final_visible_field_body(self):
        render = function_body(self.module, "private void RenderLayer(")
        # Contacts run after the first final-output export, so they can sample the actual
        # post-mask/post-warp field rather than the raw CPU areas.
        export = render.index('FindKernel("ExportMasks")')
        contacts = render.index("UpdateContacts(layer,")
        touch = render.index('FindKernel("BuildTouch")')
        self.assertLess(export, contacts, "contacts must resolve after final output export")
        self.assertLess(contacts, touch, "contacts must resolve before BuildTouch consumes GpuTouches")
        # BuildTouch only writes AuxCompose.a; when touches exist the auxiliary normalized
        # mask is exported again so the hover shader sees the new touch alpha.
        tail = render[touch:]
        self.assertIn("cs.Dispatch(kExport, gx, gy, 1);", tail)

        visibility = function_body(self.module, "private bool IsContactVisible(")
        self.assertIn("RenderTexture main = layer.MainOutRt;", visibility)
        self.assertIn("RenderTexture aux = layer.AuxOutRt;", visibility)
        self.assertIn("mainPixel.r > 0f || mainPixel.a > 0f || auxPixel.r > 0f || auxPixel.g > 0f", visibility)
        self.assertIn("RenderTexture.active = main;", visibility)
        self.assertIn("RenderTexture.active = aux;", visibility)

        update = function_body(self.module, "private bool UpdateContacts(")
        gate = update.index("if (!IsContactVisible(layer, pl.ViewportPosition)) continue;")
        self.assertLess(gate, update.index("layer.TouchPosArray[contactCount++]"),
                        "hidden points must be rejected before touch positions are written")
        self.assertLess(gate, update.index("slot.Seen = true;"),
                        "hidden points must not freshen a held contact slot")

    def test_classic_masks_threshold_before_union(self):
        accumulate = function_body(self.compute, "void AccumulateClassicMask(")
        self.assertRegex(accumulate, r"_MaskSource\.Load\(int3\(tid\.xy, 0\)\)\.a\s*>=\s*_MaskAlphaCutoff")
        self.assertIn("_MaskCoverage[tid.xy] = float4(1.0, 1.0, 1.0, 1.0);", accumulate)

        # No single global cutoff remains; each mask's own cutoff travels with it.
        self.assertNotIn("Mathf.Min(cutoff, c)", self.module)
        self.assertNotIn("hasCutoff", self.module)
        self.assertIn("_frameMaskCutoffs.Add(Mathf.Clamp01(sm.alphaCutoff))", self.module)
        self.assertIn('cs.FindKernel("AccumulateClassicMask")', self.module)
        self.assertRegex(self.module, r'cs\.SetFloat\("_MaskAlphaCutoff", _frameMaskCutoffs\[i\]\)')
        self.assertRegex(self.module, r'cs\.SetTexture\(kAccumulate, "_MaskSource", layer\.MaskScratchRt\)')
        self.assertRegex(self.module, r'cs\.SetTexture\(kAccumulate, "_MaskCoverage", layer\.MaskRt\)')

    def test_alpha_mask_provider_is_per_target_tags_and_active_only(self):
        native_mask = function_body(self.module, "private float RenderLayerNativeMask(")
        alpha_branch, classic_branch = native_mask.split("else\n", 1)
        self.assertIn("MaskTagSetContains(layer.Key.MaskTagSet, targetTag)", alpha_branch)
        self.assertIn("maskObject.activeSelf", alpha_branch)
        # r150 indexes every SpriteAlphaMask by targetTag; MaskingType.Mask is a legacy-path rule.
        self.assertNotIn("visual.IsMask", alpha_branch)
        self.assertIn("if (!visual.IsMask) continue;", classic_branch)
        self.assertNotIn("InstanceTags", self.module)
        self.assertRegex(self.module, r"MaskTagSignature\(inst\.Tag\)")

        layer_key = self.module[self.module.index("private readonly struct LayerKey"):
                                self.module.index("private enum FieldPhase")]
        self.assertIn("public readonly string MaskTagSet;", layer_key)
        self.assertIn("string.Equals(MaskTagSet, other.MaskTagSet, StringComparison.Ordinal)", layer_key)
        self.assertIn("(MaskTagSet != null ? MaskTagSet.GetHashCode() : 0)", layer_key)
        # Legacy path still respects sm.enabled and activeInHierarchy.
        classic_conditions = classic_branch.split("_frameMasks.Add", 1)[0]
        self.assertIn("!sm.enabled", classic_conditions)
        self.assertIn("!sm.gameObject.activeInHierarchy", classic_conditions)


class CpuMaskModelTests(unittest.TestCase):
    """CPU truth table mirroring the HLSL keep/threshold equations."""

    def test_inside_outside_thresholds_are_complements_inclusive(self):
        for alpha, inside in ((0.0, False), (0.49, False), (0.5, True), (1.0, True)):
            self.assertEqual(keep_native_mask(alpha, 2, 0.5), inside, alpha)
            self.assertEqual(keep_native_mask(alpha, 3, 0.5), not inside, alpha)

    def test_pre_warp_mask_allows_recomputed_outline_glow_and_zeroes_far_outside(self):
        # 1D CPU model: mask keeps indices [4..6]; ApplyNativeMask clears compose/aux outside
        # before 1-step outline + 2-pass glow dilation. Outline/glow expand into [2..3] and
        # [7..8], while far-outside pixels [0..1] and [9..10] remain strictly zero.
        size = 11
        mask_alpha = [1.0 if 4 <= i <= 6 else 0.0 for i in range(size)]
        raw_compose = [255] * size
        raw_aux_ready = [200] * size
        compose = [raw_compose[i] if keep_native_mask(mask_alpha[i], 2, 0.5) else 0 for i in range(size)]
        aux_ready = [raw_aux_ready[i] if keep_native_mask(mask_alpha[i], 2, 0.5) else 0 for i in range(size)]
        self.assertEqual(compose, [0, 0, 0, 0, 255, 255, 255, 0, 0, 0, 0])
        self.assertEqual(aux_ready, [0, 0, 0, 0, 200, 200, 200, 0, 0, 0, 0])

        ring = list(compose)
        edge = [0] * size
        glow = [0] * size
        for p in range(2):
            nxt = list(ring)
            for i in range(size):
                lo, hi = max(0, i - 1), min(size - 1, i + 1)
                mx = max(ring[lo:hi + 1])
                delta = mx - ring[i]
                if p == 0:
                    edge[i] = delta
                if delta > 0 and compose[i] != 255:
                    glow[i] = min(255, glow[i] + delta)
                nxt[i] = mx
            ring = nxt

        # Outline sits immediately outside the masked region (indices 3 and 7) and glow reaches
        # one step further (2 and 8) — neither is chopped off. Far outside stays strictly 0.
        self.assertEqual((edge[3], edge[7]), (255, 255))
        self.assertGreater(glow[2], 0)
        self.assertGreater(glow[8], 0)
        for far in (0, 1, 9, 10):
            self.assertEqual((compose[far], edge[far], glow[far], aux_ready[far]), (0, 0, 0, 0))

    def test_low_cutoff_mask_does_not_relax_a_stricter_mask(self):
        # One pixel, two classic masks: A has no coverage (cutoff 0.2), B has alpha 0.4
        # (below its own cutoff 0.5). The old global min cutoff (0.2) wrongly accepted it.
        coverage = lambda masks: [any(a[i] >= c for a, c in masks) for i in range(len(masks[0][0]))]
        self.assertEqual(coverage([([0.0], 0.2), ([0.4], 0.5)]), [False])
        # A pixel that the low-cutoff mask itself covers still counts in the union.
        self.assertEqual(coverage([([0.25], 0.2), ([0.4], 0.5)]), [True])
        # A pixel that only the strict mask covers (0.5 >= 0.5) counts as well.
        self.assertEqual(coverage([([0.0], 0.2), ([0.5], 0.5)]), [True])

    def test_contact_visibility_requires_a_visible_field_body_channel(self):
        # Mirrors IsContactVisible's exported-pixel predicate. MainOut.r/.a are the
        # active/disabled bodies; AuxOut.r/.g are the ready normal/subtract bodies.
        def visible(main, aux):
            return main["r"] > 0 or main["a"] > 0 or aux["r"] > 0 or aux["g"] > 0

        empty = {"r": 0, "g": 0, "b": 0, "a": 0}
        for main_key in ("r", "a"):
            main = dict(empty)
            main[main_key] = 1
            self.assertTrue(visible(main, empty), "visible body channel " + main_key)
        for aux_key in ("r", "g"):
            aux = dict(empty)
            aux[aux_key] = 1
            self.assertTrue(visible(empty, aux), "visible ready body channel " + aux_key)
        # A raw CPU area hit whose final body was removed by the native mask (or warp)
        # has only zero body channels and therefore cannot produce a contact.
        self.assertFalse(visible(empty, empty))
        # Outline (MainOut.g) and outer glow (MainOut.b) alone are not the field body.
        self.assertFalse(visible({"r": 0, "g": 255, "b": 255, "a": 0}, empty))


class GeneratedShaderSyncTests(unittest.TestCase):
    def test_generated_files_match_generator_output(self):
        spec = importlib.util.spec_from_file_location("pev_noise_shader_generator", GENERATOR_PATH)
        generator = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(generator)
        previous = generator.TARGET
        try:
            with tempfile.TemporaryDirectory() as temp_dir:
                generator.TARGET = Path(temp_dir)
                with redirect_stdout(io.StringIO()):
                    generator.main()
                fresh = sorted(p.name for p in Path(temp_dir).iterdir() if p.is_file())
                current = sorted(p.name for p in GENERATED_DIR.iterdir() if p.is_file())
                self.assertEqual(fresh, current)
                for name in fresh:
                    produced = (Path(temp_dir) / name).read_text(encoding="utf-8").replace("\r\n", "\n")
                    on_disk = (GENERATED_DIR / name).read_text(encoding="utf-8").replace("\r\n", "\n")
                    self.assertEqual(produced, on_disk, name)
        finally:
            generator.TARGET = previous


if __name__ == "__main__":
    unittest.main(verbosity=2)

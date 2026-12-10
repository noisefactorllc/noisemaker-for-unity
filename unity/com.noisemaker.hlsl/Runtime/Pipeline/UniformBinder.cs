// UniformBinder.cs — binds engine globals + per-pass named uniforms onto a reused
// MaterialPropertyBlock. Mirrors the named-uniform model in NMFullscreen.hlsl and
// reference/04 §10.1 (engine globals) + §10.4 (per-pass uniforms).
//
// Engine globals (set per frame, once, via Shader.SetGlobal* so every effect sees
// them through the NMFullscreen #define aliases):
//   _NM_Resolution (float4 .xy), _NM_ScreenResolution (.xy),
//   _NM_FullResolution (.xy), _NM_TileOffset (.xy),
//   _NM_Time, _NM_DeltaTime, _NM_RenderScale, _NM_AspectRatio,
//   _NM_AspectInv, _NM_InvFullRes (float2), _NM_Frame (int).
//
// Per-pass uniforms + define ints are written onto a single reused MPB
// (no per-frame allocation). Value kinds handled: number -> float, bool -> float
// (NMFullscreen tests `> 0.5`), int (defines) -> int, number array -> vec2/3/4
// (a len-9 array -> mat3, bound as a float4x4 with the 3x3 in the upper-left).
// String uniforms are member-enum names already resolved to ints upstream; if a
// raw string survives it is skipped (cannot bind a string to a shader).

using System;
using UnityEngine;
using UnityEngine.Rendering;
using Noisemaker.Hlsl.Compiler.Graph;

namespace Noisemaker.Hlsl
{
    public sealed class UniformBinder
    {
        public MidiState MidiState { get; set; }
        public AudioState AudioState { get; set; }
        public double WallTimeMilliseconds { get; set; }
        public bool Legacy1x { get; set; }

        // METAL RESERVED-WORD remap. Unity's HLSL->Metal cross-compiler does NOT mangle
        // a uniform whose name is a Metal Shading Language keyword: e.g. a reference
        // uniform `kernel` (filter/edge) becomes `FGlobals.kernel` in the generated
        // Metal, where `kernel` is the compute-function qualifier -> "expected
        // unqualified-id" compile error -> the whole shader falls back to the error
        // shader -> the pass draws nothing (cleared target). We rename such names to a
        // Metal-safe form HERE (the single bind point) and the matching .hlsl declares
        // the same safe name. The reference/graph keep the canonical name; only the
        // Unity property name is translated. Keyed by canonical name; precomputed so
        // there is no per-bind string allocation. Add a keyword here ONLY when an
        // effect actually declares a uniform with that name (and rename it in the .hlsl).
        private static readonly System.Collections.Generic.Dictionary<string, string> MetalSafeNames =
            new System.Collections.Generic.Dictionary<string, string>
            {
                { "kernel", "kernel_u" },   // filter/edge
            };
        private static string SafeName(string name)
        {
            string safe;
            return MetalSafeNames.TryGetValue(name, out safe) ? safe : name;
        }

        // Cached shader property ids for engine globals.
        private static readonly int IdResolution     = Shader.PropertyToID("_NM_Resolution");
        private static readonly int IdScreenResolution = Shader.PropertyToID("_NM_ScreenResolution");
        private static readonly int IdFullResolution = Shader.PropertyToID("_NM_FullResolution");
        private static readonly int IdTileOffset      = Shader.PropertyToID("_NM_TileOffset");
        private static readonly int IdTime            = Shader.PropertyToID("_NM_Time");
        private static readonly int IdDeltaTime       = Shader.PropertyToID("_NM_DeltaTime");
        private static readonly int IdRenderScale     = Shader.PropertyToID("_NM_RenderScale");
        private static readonly int IdAspectRatio     = Shader.PropertyToID("_NM_AspectRatio");
        private static readonly int IdAspectInv       = Shader.PropertyToID("_NM_AspectInv");
        private static readonly int IdInvFullRes      = Shader.PropertyToID("_NM_InvFullRes");
        private static readonly int IdFrame           = Shader.PropertyToID("_NM_Frame");
        private static readonly int IdViewMatrix = Shader.PropertyToID("_NM_ViewMatrix");
        private static readonly int IdProjectionMatrix = Shader.PropertyToID("_NM_ProjectionMatrix");
        private static readonly int IdInverseViewProjection = Shader.PropertyToID("_NM_InverseViewProjection");
        private static readonly int IdViewPosition = Shader.PropertyToID("_NM_ViewPosition");
        private static readonly int IdViewNear = Shader.PropertyToID("_NM_ViewNear");
        private static readonly int IdViewFar = Shader.PropertyToID("_NM_ViewFar");
        private static readonly int IdViewTanHalfFov = Shader.PropertyToID("_NM_ViewTanHalfFov");
        private static readonly int IdViewOrthoHeight = Shader.PropertyToID("_NM_ViewOrthoHeight");
        private static readonly int IdViewClipDepthScale = Shader.PropertyToID("_NM_ViewClipDepthScale");

        private static readonly ProgramCameraSpec DefaultCamera = new ProgramCameraSpec();
        private static readonly UniformSpec CameraPositionRange = new UniformSpec { Min = -100, Max = 100 };
        private static readonly UniformSpec CameraUpRange = new UniformSpec { Min = -1, Max = 1 };
        private static readonly UniformSpec CameraFovRange = new UniformSpec { Min = 1, Max = 179 };
        private static readonly UniformSpec CameraHeightRange = new UniformSpec { Min = 0.01, Max = 100 };
        private static readonly UniformSpec CameraDepthRange = new UniformSpec { Min = 0.0001, Max = 10000 };

        internal void SetProgramCamera(ProgramCameraSpec camera, int width, int height,
            float fullWidth, float fullHeight, float tileX, float tileY, float time)
        {
            camera ??= DefaultCamera;
            Vector3 CameraVector(string field, double[] literal, UniformSpec range)
            {
                if (literal == null || literal.Length != 3)
                    throw new InvalidOperationException("ERR_CAMERA_REFUSED");
                return new Vector3(
                    (float)CameraValue(camera, field, 0, literal[0], range, time),
                    (float)CameraValue(camera, field, 1, literal[1], range, time),
                    (float)CameraValue(camera, field, 2, literal[2], range, time));
            }

            var eye = CameraVector("pos", camera.Pos, CameraPositionRange);
            var target = CameraVector("target", camera.Target, CameraPositionRange);
            var up = CameraVector("up", camera.Up, CameraUpRange);
            double fov = CameraValue(camera, "fov", 0, camera.Fov, CameraFovRange, time);
            double orthoHeight = CameraValue(camera, "height", 0, camera.Height, CameraHeightRange, time);
            double near = CameraValue(camera, "near", 0, camera.Near, CameraDepthRange, time);
            double far = CameraValue(camera, "far", 0, camera.Far, CameraDepthRange, time);
            if (!Finite(eye) || !Finite(target) || !Finite(up) || eye.Equals(target) ||
                !double.IsFinite(fov) || fov <= 0 || fov > 179 ||
                !float.IsFinite((float)orthoHeight) || orthoHeight <= 0 ||
                !float.IsFinite((float)near) || !float.IsFinite((float)far) || near <= 0 || far <= near)
                throw new InvalidOperationException("ERR_CAMERA_REFUSED");

            Matrix4x4 view = BuildView(eye, target, up);
            double tanHalfFov = Math.Tan(fov * Math.PI / 360);
            double halfHeight = near * tanHalfFov;
            double halfWidth = halfHeight * ((double)fullWidth / fullHeight);
            double left = -halfWidth + 2 * halfWidth * tileX / fullWidth;
            double rightEdge = -halfWidth + 2 * halfWidth * (tileX + width) / fullWidth;
            double bottom = -halfHeight + 2 * halfHeight * tileY / fullHeight;
            double top = -halfHeight + 2 * halfHeight * (tileY + height) / fullHeight;
            var projection = new Matrix4x4
            {
                m00 = (float)(2 * near / (rightEdge - left)),
                m02 = (float)((rightEdge + left) / (rightEdge - left)),
                m11 = (float)(2 * near / (top - bottom)),
                m12 = (float)((top + bottom) / (top - bottom)),
                m22 = (float)((far + near) / (near - far)),
                m23 = (float)(2 * near * far / (near - far)),
                m32 = -1f
            };
            var inverseViewProjection = (projection * view).inverse;
            if (!Finite(view) || !Finite(projection) || !Finite(inverseViewProjection) ||
                projection.m00 == 0 || projection.m11 == 0 || projection.m23 == 0)
                throw new InvalidOperationException("ERR_CAMERA_REFUSED");

            Shader.SetGlobalMatrix(IdViewMatrix, view);
            Shader.SetGlobalMatrix(IdProjectionMatrix, projection);
            Shader.SetGlobalMatrix(IdInverseViewProjection, inverseViewProjection);
            Shader.SetGlobalVector(IdViewPosition, new Vector4(eye.x, eye.y, eye.z, 0f));
            Shader.SetGlobalFloat(IdViewNear, (float)near);
            Shader.SetGlobalFloat(IdViewFar, (float)far);
            Shader.SetGlobalFloat(IdViewTanHalfFov, (float)tanHalfFov);
            Shader.SetGlobalFloat(IdViewOrthoHeight, (float)orthoHeight);
            Shader.SetGlobalFloat(IdViewClipDepthScale, SystemInfo.usesReversedZBuffer ? -0.5f : 0.5f);
        }

        private double CameraValue(ProgramCameraSpec camera, string name, int index, double literal,
            UniformSpec range, float time)
        {
            if (!camera.Bindings.TryGetValue(name, out JsonValue[] bindings) ||
                bindings == null || index >= bindings.Length || bindings[index] == null)
                return literal;
            return Automation.Evaluate(bindings[index], time, range, MidiState, AudioState, WallTimeMilliseconds);
        }

        private static Matrix4x4 BuildView(Vector3 eye, Vector3 target, Vector3 up)
        {
            double x = (double)eye.x - target.x;
            double y = (double)eye.y - target.y;
            double z = (double)eye.z - target.z;
            var view = Matrix4x4.identity;
            if (Math.Abs(x) < 1e-6 && Math.Abs(y) < 1e-6 && Math.Abs(z) < 1e-6)
                return view;

            double length = Math.Sqrt(x * x + y * y + z * z);
            var backward = new Vector3((float)(x / length), (float)(y / length), (float)(z / length));
            if (up.Equals(Vector3.zero)) up = Vector3.up;
            var right = Vector3.Cross(up, backward);
            if (right.Equals(Vector3.zero))
            {
                up = up.x == 0 && up.y == 0
                    ? Vector3.up
                    : Vector3.Dot(-backward, up) < 0 ? Vector3.back : Vector3.forward;
                right = Vector3.Cross(up, backward);
            }
            double rightLength = Math.Sqrt((double)right.x * right.x + (double)right.y * right.y + (double)right.z * right.z);
            right = new Vector3((float)(right.x / rightLength), (float)(right.y / rightLength), (float)(right.z / rightLength));
            var viewUp = Vector3.Cross(backward, right);
            view.SetRow(0, ViewRow(right, eye));
            view.SetRow(1, ViewRow(viewUp, eye));
            view.SetRow(2, ViewRow(backward, eye));
            return view;
        }

        private static Vector4 ViewRow(Vector3 axis, Vector3 eye)
        {
            return new Vector4(axis.x, axis.y, axis.z, -Vector3.Dot(axis, eye));
        }

        private static bool Finite(Vector3 value)
        {
            return float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
        }

        private static bool Finite(Matrix4x4 matrix)
        {
            for (int index = 0; index < 16; index++)
                if (!float.IsFinite(matrix[index])) return false;
            return true;
        }

        // Set the per-frame engine globals. Use SetGlobal* so the #define-aliased
        // bare names resolve in every effect shader regardless of MPB.
        public void SetEngineGlobals(int width, int height,
            float fullResX, float fullResY, float tileX, float tileY,
            float time, float deltaTime, float renderScale, int frame)
        {
            Shader.SetGlobalVector(IdResolution, new Vector4(width, height, 0f, 0f));
            Shader.SetGlobalVector(IdScreenResolution, new Vector4(width, height, 0f, 0f));
            Shader.SetGlobalVector(IdFullResolution, new Vector4(fullResX, fullResY, 0f, 0f));
            Shader.SetGlobalVector(IdTileOffset, new Vector4(tileX, tileY, 0f, 0f));
            Shader.SetGlobalFloat(IdTime, time);
            Shader.SetGlobalFloat(IdDeltaTime, deltaTime);
            Shader.SetGlobalFloat(IdRenderScale, renderScale);
            // aspectRatio alias is fullResolution.x/.y in NMFullscreen, but we also
            // expose the precomputed value for any shader binding it directly.
            float aspect = fullResY != 0f ? fullResX / fullResY : 1f;
            Shader.SetGlobalFloat(IdAspectRatio, aspect);
            // noisemaker@a7ba29d7: aspectInv and invFullResolution are CPU-computed
            // correctly-rounded reciprocals, so shader mains multiply by them
            // instead of evaluating an in-shader division (both reference backends
            // then evaluate the same correctly-rounded multiply). Same math here:
            // float division, not a reciprocal approximation.
            Shader.SetGlobalFloat(IdAspectInv, 1f / aspect);
            Shader.SetGlobalVector(IdInvFullRes, new Vector4(
                fullResX != 0f ? 1f / fullResX : 0f,
                fullResY != 0f ? 1f / fullResY : 0f, 0f, 0f));
            Shader.SetGlobalInt(IdFrame, frame);
        }

        internal void QueueSimulationTime(CommandBuffer commands, float time, float deltaTime, int frame)
        {
            commands.SetGlobalFloat(IdTime, time);
            commands.SetGlobalFloat(IdDeltaTime, deltaTime);
            commands.SetGlobalInt(IdFrame, frame);
        }

        // Write a pass's resolved uniforms + define ints onto the reused MPB.
        // The MPB must be cleared by the caller (Clear()) before each pass to avoid
        // stale values bleeding across passes that omit a uniform.
        // normalizedTime is the 0..1 render time (reference/04 §10.4) used to evaluate
        // per-frame automation (oscillator) uniforms.
        public void BindPassUniforms(MaterialPropertyBlock mpb, Pass pass, float normalizedTime)
        {
            // Index-based iteration avoids the OrderedMap enumerator boxing per frame.
            // Define ints (compile-time consts bound as runtime ints; PORTING-GUIDE).
            int defCount = pass.Defines.Count;
            for (int di = 0; di < defCount; di++)
            {
                var d = pass.Defines.EntryAt(di);
                mpb.SetInt(SafeName(d.Key), d.Value);
            }

            // Named uniforms.
            int uCount = pass.Uniforms.Count;
            for (int ui = 0; ui < uCount; ui++)
            {
                var kv = pass.Uniforms.EntryAt(ui);
                string name = SafeName(kv.Key);
                UniformValue v = kv.Value;
                switch (v.Kind)
                {
                    case UniformValueKind.Number:
                        mpb.SetFloat(name, v.AsFloat);
                        break;
                    case UniformValueKind.Bool:
                        // NMFullscreen tests `> 0.5`; pass 1.0/0.0.
                        mpb.SetFloat(name, v.Bool ? 1f : 0f);
                        break;
                    case UniformValueKind.NumberArray:
                        // A length-9 array is a mat3 — the ONLY matrix uniform in the
                        // effect set (cubeBasis on renderCubemap3d/Surface; verified no
                        // other uniform resolves to a 9-element array). Bind it as a
                        // float4x4 (3x3 upper-left); shorter arrays stay vec2/3/4.
                        if (v.NumberArray != null && v.NumberArray.Count == 9)
                            BindMatrix3(mpb, name, v.NumberArray);
                        else
                            BindVector(mpb, name, v.NumberArray);
                        break;
                    case UniformValueKind.String:
                        // Should be resolved to int upstream; cannot bind a string.
                        // TODO(verify): confirm normalizer resolves all member-enum
                        // names to numeric uniforms (reference/03 enum resolution).
                        break;
                    case UniformValueKind.Object:
                        // Automation configs (Oscillator/Midi/Audio) are evaluated
                        // recursively against the current frame/input snapshot.
                        BindAutomation(mpb, kv.Key, name, v.Object, pass, normalizedTime);
                        break;
                    case UniformValueKind.Null:
                    default:
                        break;
                }
            }
        }

        private static void BindVector(MaterialPropertyBlock mpb, string name,
            System.Collections.Generic.IReadOnlyList<double> arr)
        {
            if (arr == null || arr.Count == 0) return;
            float x = (float)arr[0];
            float y = arr.Count > 1 ? (float)arr[1] : 0f;
            float z = arr.Count > 2 ? (float)arr[2] : 0f;
            float w = arr.Count > 3 ? (float)arr[3] : 0f;
            mpb.SetVector(name, new Vector4(x, y, z, w));
        }

        // Bind a mat3 (9 floats, COLUMN-MAJOR [col0|col1|col2] — exactly the layout
        // the reference uploads via gl.uniformMatrix3fv(loc, /*transpose*/false, value),
        // e.g. cubeCamera.faceBasisMat3 = [right | up | forward]) as a float4x4 with the
        // 3x3 in the upper-left and the 4th row/col = identity. Unity guarantees HLSL
        // `_mRC == csMatrix.mRC`, so the shader recovers the original columns with
        // cubeBasis._m00_m10_m20 / _m01_m11_m21 / _m02_m12_m22 (see RenderCubemap*.hlsl),
        // reproducing GLSL's column-vector product cubeBasis * vec3(...) without relying
        // on HLSL's matrix storage/mul() convention.
        private static void BindMatrix3(MaterialPropertyBlock mpb, string name,
            System.Collections.Generic.IReadOnlyList<double> arr)
        {
            if (arr == null || arr.Count < 9) return;
            Matrix4x4 m = Matrix4x4.identity;
            m.SetColumn(0, new Vector4((float)arr[0], (float)arr[1], (float)arr[2], 0f));
            m.SetColumn(1, new Vector4((float)arr[3], (float)arr[4], (float)arr[5], 0f));
            m.SetColumn(2, new Vector4((float)arr[6], (float)arr[7], (float)arr[8], 0f));
            mpb.SetMatrix(name, m);
        }

        // Automation binding (reference/04 §10.4 resolveUniformValue). The recursive
        // evaluator resolves oscillator/MIDI/audio values and applies the consumer
        // parameter range. canonicalName is the graph key; safeName is the shader key.
        private void BindAutomation(MaterialPropertyBlock mpb,
            string canonicalName, string safeName, JsonValue cfg, Pass pass,
            float normalizedTime)
        {
            if (cfg == null || cfg.Kind != JsonKind.Object) return;
            UniformSpec spec = null;
            if (pass.UniformSpecs != null)
                pass.UniformSpecs.TryGetValue(canonicalName, out spec);
            double value = Automation.Evaluate(cfg, normalizedTime, spec,
                MidiState, AudioState, WallTimeMilliseconds, Legacy1x);
            mpb.SetFloat(safeName, (float)value);
        }
    }
}

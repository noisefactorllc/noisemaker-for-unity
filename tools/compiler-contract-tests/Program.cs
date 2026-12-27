using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Noisemaker.Hlsl;
using Noisemaker.Hlsl.Compiler;
using Noisemaker.Hlsl.Compiler.Graph;

namespace CompilerContractTests
{
    static class Program
    {
        private static int _failures;

        static int Main()
        {
            TestMidiSelector();
            TestAudioSelector();
            TestInvalidSelectors();
            TestMixedPositionalAndKeywordArguments();
            TestUnknownKeywordOrder();
            TestRawEnum();
            TestOwnChoicePrecedence();
            TestMidiExpressionCompiler();
            TestMidiExpressionRuntime();
            TestDefaultAudioChannels();
            TestClonePreservesSelectors();
            TestNestedAutomationCompiler();
            TestAutomationCycleAndDepthGuards();
            TestNestedAutomationRuntime();
            TestAutomatedRepeatCount();
            TestExternalInputSelection();
            TestNestedAudioRequirements();
            TestInvalidAudioDoesNotCaptureNestedInput();
            TestAudioTaggedEffectRequirements();
            TestChainedVariableAlias();
            TestFilterAdjustAndExpiredEffects();
            TestParticleBaseColorDefaults();
            TestRetiredParameterAliases();
            TestOutputSurfaceRangeEnforcement();
            TestHlslIncludeDirectivesResolve();
            TestDiagnosticSourceColumnsAndLocations();
            TestLetOrderReadsBeforeLet();
            TestLetReassignmentOrder();
            TestStructuredLexerDiagnostics();
            TestStructuredParserDiagnostics();
            TestStructuredParserDiagnosticsP003Automation();
            TestStructuredParserDiagnosticsP004Search();
            TestStructuredParserDiagnosticsP005Output();
            TestStructuredParserDiagnosticsP006Subchain();
            TestSubchainArgumentDiagnosticsGAP027();
            TestStructuredParserDiagnosticsP007CallForm();
            TestStructuredParserDiagnosticsP001RemainingExpectations();
            TestNumberCoercionDiagnostics();
            TestValidCallForms();
            TestRenderLandscape3dFilteringDefines();
            TestGap004TexturePolicyContract();
            TestGap005PassFieldsContract();
            TestGap006TexturePoolability();
            TestGap016GraphPreflight();
            TestVec2Vec4CallArgs();
            TestStatefulInstanceState();
            TestProgramCameraCompiler();
            TestProgramSeedDirective();
            TestBareOscKindPositional();
            TestOscNoise2d();
            TestLetDoesNotShadowAutomationEnums();
            TestLetChainBindingsWithoutS006();
            TestLetArgScopeSeeds();
            TestRecursiveLetCalls();
            TestContracts2x();
            TestLightingHeightTexBinding();
            TestLabelledFeedbackReorder();
            TestSavedEffectLabelLocations();
            TestSavedBareNoiseName();
            TestCapturedArgumentRebind();
            TestCopiedHeldCallAfterRebind();
            TestPerlinExportDefaults();
            TestBareRebindAndRandomLetMarks();
            TestVolumeToInlineSolidTransition();
            TestInlineStarterParticleAndConsumerChannels();
            TestExportedParticleGraphIntake();
            TestVectorUniformSpecRoundTrip();
            TestExportedProgramCameraIntake();
            TestColorVectorCoercion();
            TestVec2AndVec3InvalidArgumentDefaults();
            TestStringChoiceArguments();
            TestLetAndChoiceCollision();

            Console.WriteLine($"compiler contract tests: {(_failures == 0 ? "PASS" : "FAIL")} ({_failures} failures)");

            return _failures == 0 ? 0 : 1;
        }

        private static Node ParseExpression(string expression)
        {
            ProgramNode program = Parser.Parse(
                Lexer.Lex("search synth\nlet input = " + expression + "\n"),
                new EffectRegistry());
            return program.Vars[0].Expr;
        }

        private static void TestMidiExpressionCompiler()
        {
            try
            {
                string[] modes = { "cc", "cc14", "nrpn", "pitchBend", "pressure", "polyPressure" };
                for (int i = 0; i < modes.Length; i++)
                {
                    JsonValue value = CompileProbe("automationProbe(amount: midi(2, midiMode." + modes[i] + ", nrpn: 42)).write(o0)")
                        .Passes[0].Uniforms["amount"].Object;
                    Check(value.Get("mode").AsNumber == i + 5, "expression MIDI enum " + modes[i]);
                }
                JsonValue zone = CompileProbe("let members = 3\nlet voice = midi(zone: midiZone.upper, members: members, mode: midiMode.pressure)\nautomationProbe(amount: voice).write(o0)")
                    .Passes[0].Uniforms["amount"].Object;
                Check(zone.Get("zone").AsNumber == 1 && zone.Get("members").AsNumber == 3 && !zone.Has("channel"),
                    "MPE selectors survive variables, cloning and graph serialization");
                foreach (string expression in new[] { "midi(17, midiMode.cc)", "midi(2, midiMode.cc14, cc: 32)", "midi(2, midiMode.nrpn)", "midi(zone: midiZone.lower, members: 0)" })
                {
                    JsonValue invalid = CompileProbe("automationProbe(amount: " + expression + ").write(o0)").Passes[0].Uniforms["amount"].Object;
                    Check(invalid.Get("_invalid").AsBool, "invalid MIDI selector fails closed");
                }
                string[] noteModes = { "noteChange", "gateNote", "gateVelocity", "triggerNote", "velocity" };
                foreach (string m in noteModes)
                {
                    foreach (int ch in new[] { 1, 16 })
                    {
                        JsonValue valid = CompileProbe("automationProbe(amount: midi(channel: " + ch + ", mode: midiMode." + m + ")).write(o0)").Passes[0].Uniforms["amount"].Object;
                        Check(valid.Get("channel").AsNumber == ch && valid.Get("_invalid") == null,
                            "legacy note mode " + m + " accepts static channel " + ch);
                    }
                    foreach (string badCh in new[] { "0", "17", "1.5", "true", "\"1\"", "osc()" })
                    {
                        bool failedClosed = false;
                        try
                        {
                            JsonValue invalid = CompileProbe("automationProbe(amount: midi(channel: " + badCh + ", mode: midiMode." + m + ")).write(o0)").Passes[0].Uniforms["amount"].Object;
                            failedClosed = invalid.Get("_invalid") != null && invalid.Get("_invalid").AsBool;
                        }
                        catch (Exception ex) when (ex.Message.Contains("ERR_COMPILATION_FAILED"))
                        {
                            failedClosed = true;
                        }
                        Check(failedClosed, "legacy note mode " + m + " rejects invalid channel " + badCh);
                    }
                }
                JsonValue audio = CompileProbe("automationProbe(amount: audio(audioBand.raw, channel:32)).write(o0)").Passes[0].Uniforms["amount"].Object;
                Check(audio.Get("channel").AsNumber == 32 && !audio.Get("_invalid").AsBool, "default audio channel32 compiles");
                audio = CompileProbe("automationProbe(amount: audio(audioBand.raw, channel:33)).write(o0)").Passes[0].Uniforms["amount"].Object;
                Check(audio.Get("_invalid").AsBool, "audio channels above32 fail closed");
            }
            catch (Exception e) { Check(false, "expression MIDI/audio compiler: " + e.Message); }
        }

        private static void TestMidiExpressionRuntime()
        {
            var midi = new MidiState();
            midi.HandleMessage(new byte[] { 0xb1, 1, 64 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb1, 33, 1 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb1, 99, 0 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb1, 98, 42 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb1, 6, 93 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb1, 38, 96 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xe1, 0, 32 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xd1, 90 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0x91, 60, 100 }, "a", "Controller", 1000);
            midi.HandleMessage(new byte[] { 0xa1, 60, 80 }, "a", "Controller");
            string[] modes = { "cc", "cc14", "nrpn", "pitchBend", "pressure", "polyPressure" };
            double[] expected = { 64.0/127, 8193.0/16383, 12000.0/16383, 4096.0/16383, 90.0/127, 80.0/127 };
            for (int i = 0; i < modes.Length; i++)
            {
                JsonValue value = CompileProbe("automationProbe(amount: midi(2, midiMode." + modes[i] + ", nrpn:42)).write(o0)")
                    .Passes[0].Uniforms["amount"].Object;
                CheckApprox(Automation.Evaluate(value,0,null,midi,null,1000), expected[i], 1e-12, "MIDI expression " + modes[i]);
                value = CompileProbe("automationProbe(amount: midi(zone:midiZone.lower, mode:midiMode." + modes[i] + ", nrpn:42)).write(o0)")
                    .Passes[0].Uniforms["amount"].Object;
                CheckApprox(Automation.Evaluate(value,0,null,midi,null,1000), expected[i], 1e-12, "MPE expression " + modes[i]);
            }
            foreach (int mode in new[] { 5, 6 })
            {
                var value = JsonValue.Parse("{\"type\":\"Midi\",\"mode\":" + mode + ",\"channel\":2,\"min\":0.2,\"max\":0.8,\"cc\":null}");
                CheckApprox(Automation.Evaluate(value,0,null,midi,null,1000), 0.2 + 0.6 * expected[mode - 5], 1e-12,
                    "null CC selects controller1 for mode " + mode);
                value.AsObject["cc"] = JsonValue.Of(true);
                Check(Automation.Evaluate(value,0,null,midi,null,1000) == 0.2, "boolean CC remains invalid");
                value.AsObject["cc"] = JsonValue.Of("1");
                Check(Automation.Evaluate(value,0,null,midi,null,1000) == 0.2, "string CC remains invalid");
            }
            midi.HandleMessage(new byte[] { 0xb1, 33, 127 }, "b", "Other");
            Check(midi.GetChannel(2).Cc14[1] == 127, "CC14 never pairs bytes from different ports");
            midi.DisconnectPort("b");
            Check(midi.GetChannel(2).Cc14[1] == 0 && midi.GetChannel(2).Cc[1] == 64,
                "disconnect clears only source-owned controller values");
            midi.HandleMessage(new byte[] { 0x91, 64, 127 }, "a", "Controller", 1001);
            midi.HandleMessage(new byte[] { 0x81, 64, 0 }, "a", "Controller");
            Check(midi.GetZoneVoice(0).Key == 60, "MPE falls back to older physically held note");
            midi.HandleMessage(new byte[] { 0xb0, 101, 0 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb0, 100, 6 }, "a", "Controller");
            midi.HandleMessage(new byte[] { 0xb0, 6, 3 }, "a", "Controller");
            MidiState port = midi.RegisterPort("a", "Controller");
            Check(port.LowerZoneMembers == 3 && port.UpperZoneMembers == 0 && midi.GetZoneVoice(0) == null,
                "MCM sets member count and clears reassigned notes");
            midi.HandleMessage(new byte[] { 0xb0, 6, 1 }, "a", "Controller");
            Check(port.LowerZoneMembers == 1, "MCM retains the active RPN6 transaction");
            midi.SetPortInventory(new[] { new MidiPortInfo { Id="a", Name="Controller" }, new MidiPortInfo { Id="unopened", Name="Controller" } });
            JsonValue selected = CompileProbe("automationProbe(amount:midi(2,midiMode.pressure,name:\"Controller\")).write(o0)").Passes[0].Uniforms["amount"].Object;
            Check(Automation.Evaluate(selected,0,null,midi,null,1000) == 0, "unopened duplicate MIDI name is ambiguous");
            var direct = new MidiState(); direct.GetChannel(2).NoteOn(72,100,1000);
            Check(direct.GetZoneVoice(0)?.Key == 72, "direct host NoteOn is visible to MPE");
            direct.GetChannel(2).NoteOff();
            Check(direct.GetZoneVoice(0) == null, "keyless NoteOff clears held notes");
        }

        private static void TestDefaultAudioChannels()
        {
            var audio = new AudioState();
            audio.RegisterDefaultChannels(32);
            audio.GetDefaultChannelState(32).SetRaw(-0.5);
            JsonValue value = CompileProbe("automationProbe(amount:audio(audioBand.raw,channel:32)).write(o0)").Passes[0].Uniforms["amount"].Object;
            Check(Automation.Evaluate(value,0,null,null,audio,1000) == 0.25, "default audio channel32 supplies raw sample");
            audio.SetRaw(1); audio.ResetAggregate();
            Check(Automation.Evaluate(value,0,null,null,audio,1000) == 0.25, "aggregate reset preserves selected audio");
            audio.DisconnectDefaultInput();
            Check(Automation.Evaluate(value,0,null,null,audio,1000) == 0, "disconnected default raw is unavailable");
            audio.RegisterDefaultChannels(32); audio.GetDefaultChannelState(32).SetRaw(0);
            Check(Automation.Evaluate(value,0,null,null,audio,1000) == 0.5, "ready zero differs from unavailable raw");
            AudioState removed = audio.GetDefaultChannelState(32); audio.RegisterDefaultChannels(2);
            Check(!removed.RawReady && audio.GetDefaultChannelState(32) == null, "shrunk default channels reset before removal");
        }

        private static void TestMidiSelector()
        {
            var midi = (MidiNode)ParseExpression(
                "midi(channel: 2, midiMode.triggerNote, 0.25, 0.75, 0.5, " +
                "name: \"Controller\", id: \"port-a\")");

            Check(((MemberNode)midi.Mode).Path[1] == "triggerNote", "MIDI dense mode");
            Check(((NumberNode)midi.Min).Value == 0.25, "MIDI dense min");
            Check(((NumberNode)midi.Max).Value == 0.75, "MIDI dense max");
            Check(((NumberNode)midi.Sensitivity).Value == 0.5, "MIDI dense sensitivity");
            Check(((StringNode)midi.Name).Value == "Controller", "MIDI name selector");
            Check(((StringNode)midi.Id).Value == "port-a", "MIDI id selector");
        }

        private static void TestAudioSelector()
        {
            var audio = (AudioNode)ParseExpression(
                "audio(band: audioBand.raw, 0.25, 0.75, channel: 2, " +
                "name: \"Interface\", id: \"device-b\")");

            Check(((MemberNode)audio.Band).Path[1] == "raw", "audio raw band");
            Check(((NumberNode)audio.Min).Value == 0.25, "audio dense min");
            Check(((NumberNode)audio.Max).Value == 0.75, "audio dense max");
            Check(((NumberNode)audio.Channel).Value == 2, "audio channel selector");
            Check(((StringNode)audio.Name).Value == "Interface", "audio name selector");
            Check(((StringNode)audio.Id).Value == "device-b", "audio id selector");
        }

        private static void TestInvalidSelectors()
        {
            string[] invalid =
            {
                "midi(1, id: \"port-a\")",
                "midi(1, midiMode.velocity, 0, 1, 1, \"Controller\")",
                "midi(1, bogus: 1)",
                "midi(1, name: Controller)",
                "midi(1, name: \"\")",
                "audio(audioBand.low, name: \"Interface\")",
                "audio(audioBand.low, id: \"device-b\")",
                "audio(audioBand.low, 0, 1, 2)",
                "audio(audioBand.low, bogus: 1)",
                "audio(audioBand.low, channel: 1, name: Interface)",
                "audio(audioBand.low, channel: 1, name: \"\")",
            };

            foreach (string source in invalid)
            {
                bool threw = false;
                try { ParseExpression(source); }
                catch (DslSyntaxError) { threw = true; }
                Check(threw, "invalid selector rejected: " + source);
            }
        }

        private static void TestUnknownKeywordOrder()
        {
            CheckError(
                "midi(1, zzz: 1, aaa: 2)",
                "midi() unknown parameter 'zzz' at line 2 col 13. Valid: channel, mode, min, max, sensitivity, name, id, cc, nrpn, zone, members");
            CheckError(
                "audio(audioBand.low, zzz: 1, aaa: 2)",
                "audio() unknown parameter 'zzz' at line 2 col 13. Valid: band, min, max, channel, name, id");
        }

        private static void TestMixedPositionalAndKeywordArguments()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            void AssertSolid(string label, string src, double[] expectedColor, double expectedAlpha, int expectedS002)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    int s002 = 0;
                    foreach (var d in val.Diagnostics) if (d.Code == "S002") s002++;
                    Check(s002 == expectedS002 && val.Diagnostics.Count == expectedS002,
                        label + ": expected " + expectedS002 + " S002 diagnostic(s) (got s002=" + s002 + ", total=" + val.Diagnostics.Count + ")");
                    RenderGraph g = DslCompiler.Compile(src, reg);
                    Pass p = g.Passes.Find(pass => pass.EffectKey == "synth.solid");
                    UniformValue cuv = null;
                    UniformValue auv = null;
                    bool colorOk = p != null && p.Uniforms.TryGetValue("color", out cuv) &&
                        cuv.Kind == UniformValueKind.NumberArray && cuv.NumberArray != null &&
                        cuv.NumberArray.Count == expectedColor.Length;
                    for (int k = 0; colorOk && k < expectedColor.Length; k++)
                        if (Math.Abs(cuv.NumberArray[k] - expectedColor[k]) > 1e-12) colorOk = false;
                    bool alphaOk = p != null && p.Uniforms.TryGetValue("alpha", out auv) &&
                        Math.Abs(auv.Number - expectedAlpha) <= 1e-12;
                    Check(colorOk && alphaOk, label + ": solid color/alpha matches expected");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            // 1-2. Positional before keyword, keyword before positional, and positional filling next unfilled slot.
            AssertSolid("mixed solid(#ff0000, alpha: 0.5)",
                "search synth\nseed 7\nsolid(#ff0000, alpha: 0.5).write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 0.5, 0);
            AssertSolid("mixed solid(alpha: 0.5, #ff0000)",
                "search synth\nseed 7\nsolid(alpha: 0.5, #ff0000).write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 0.5, 0);
            AssertSolid("mixed solid(color: #ff0000, 0.5)",
                "search synth\nseed 7\nsolid(color: #ff0000, 0.5).write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 0.5, 0);
            AssertSolid("mixed from(synth, solid(#ff0000, alpha: 0.5))",
                "search synth\nfrom(synth, solid(#ff0000, alpha: 0.5)).write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 0.5, 0);

            // 3. Mixed osc() with positional min/max and keyword type, plus positional type + keyword min + positional max.
            try
            {
                string oscSrc = "search synth\nseed 7\nnoise(octaves: osc(1, 4, type: oscKind.sine)).write(o0)\nrender(o0)\n";
                var oscVal = Validator.Validate(Parser.Parse(Lexer.Lex(oscSrc), reg), reg);
                Check(oscVal.Diagnostics.Count == 0, "mixed osc(1, 4, type: oscKind.sine) validates with 0 diagnostics");
                RenderGraph oscGraph = DslCompiler.Compile(oscSrc, reg);
                Pass noisePass = oscGraph.Passes.Find(p => p.EffectKey == "synth.noise");
                JsonValue octObj = noisePass != null && noisePass.Uniforms.TryGetValue("octaves", out UniformValue ou) ? ou.Object : null;
                Check(octObj != null && octObj.Get("type").AsString == "Oscillator" &&
                      Math.Abs(octObj.Get("oscType").AsNumber - 0.0) <= 1e-12 &&
                      Math.Abs(octObj.Get("min").AsNumber - 1.0) <= 1e-12 &&
                      Math.Abs(octObj.Get("max").AsNumber - 1.0) <= 1e-12,
                    "mixed osc(1, 4, type: oscKind.sine) binds oscType=0 and positional min=1, max=4 (clamped to 1)");

                string oscSrc2 = "search synth\nseed 7\nnoise(octaves: osc(oscKind.tri, min: 0.2, 0.8)).write(o0)\nrender(o0)\n";
                var oscVal2 = Validator.Validate(Parser.Parse(Lexer.Lex(oscSrc2), reg), reg);
                Check(oscVal2.Diagnostics.Count == 0, "mixed osc(oscKind.tri, min: 0.2, 0.8) validates with 0 diagnostics");
                RenderGraph oscGraph2 = DslCompiler.Compile(oscSrc2, reg);
                Pass noisePass2 = oscGraph2.Passes.Find(p => p.EffectKey == "synth.noise");
                JsonValue octObj2 = noisePass2 != null && noisePass2.Uniforms.TryGetValue("octaves", out UniformValue ou2) ? ou2.Object : null;
                Check(octObj2 != null && octObj2.Get("type").AsString == "Oscillator" &&
                      Math.Abs(octObj2.Get("oscType").AsNumber - 1.0) <= 1e-12 &&
                      Math.Abs(octObj2.Get("min").AsNumber - 0.2) <= 1e-12 &&
                      Math.Abs(octObj2.Get("max").AsNumber - 0.8) <= 1e-12,
                    "mixed osc(oscKind.tri, min: 0.2, 0.8) binds oscType=1, min=0.2, max=0.8");
            }
            catch (Exception ex)
            {
                Check(false, "mixed osc() threw " + ex.GetType().Name + ": " + ex.Message);
            }

            // Mixed ordinary effect call with positional + keyword args.
            try
            {
                string noiseSrc = "search synth\nseed 7\nnoise(10, octaves: 3).write(o0)\nrender(o0)\n";
                var noiseVal = Validator.Validate(Parser.Parse(Lexer.Lex(noiseSrc), reg), reg);
                Check(noiseVal.Diagnostics.Count == 0, "mixed noise(10, octaves: 3) validates with 0 diagnostics");
                RenderGraph noiseGraph = DslCompiler.Compile(noiseSrc, reg);
                Pass np = noiseGraph.Passes.Find(p => p.EffectKey == "synth.noise");
                Check(np != null && np.Uniforms.TryGetValue("octaves", out UniformValue oc) && Math.Abs(oc.Number - 3.0) <= 1e-12,
                    "mixed noise(10, octaves: 3) sets octaves=3");
            }
            catch (Exception ex)
            {
                Check(false, "mixed noise(10, octaves: 3) threw " + ex.GetType().Name + ": " + ex.Message);
            }

            // 4. Invalid mixed vec3 constructor inside color arg parses cleanly and emits one S002 + default color.
            AssertSolid("mixed solid(color: vec3(1, 0, y: 0)) gives S002 and default grey",
                "search synth\nseed 7\nsolid(color: vec3(1, 0, y: 0)).write(o0)\nrender(o0)\n",
                new[] { 0.5, 0.5, 0.5 }, 1.0, 1);

            // 5. Excess positional argument on a mixed call reports S009 error.
            try
            {
                string excessSrc = "search synth\nseed 7\nsolid(#ff0000, 0.5, alpha: 0.25).write(o0)\nrender(o0)\n";
                var excessVal = Validator.Validate(Parser.Parse(Lexer.Lex(excessSrc), reg), reg);
                Check(excessVal.Diagnostics.Exists(d => d.Code == "S009" && d.Severity == DiagnosticSeverity.Error),
                    "excess positional in solid(#ff0000, 0.5, alpha: 0.25) reports S009 error");
            }
            catch (Exception ex)
            {
                Check(false, "excess positional S009 check threw " + ex.GetType().Name + ": " + ex.Message);
            }

            // 6. Let-merged positionals bind by slot index (not shifted into later slots) when neither side is written mixed.
            AssertSolid("let-merged kw color + positional slot 0 keeps alpha default",
                "search synth\nlet s = solid(color: #ff0000)\ns(0.5).write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 1.0, 0);
            AssertSolid("let-merged kw alpha + positional color fills both",
                "search synth\nlet s = solid(alpha: 0.5)\ns(#ff0000).write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 0.5, 0);
            AssertSolid("let holding written mixed solid(#ff0000, alpha: 0.5)",
                "search synth\nlet s = solid(#ff0000, alpha: 0.5)\ns().write(o0)\nrender(o0)\n",
                new[] { 1.0, 0.0, 0.0, 1.0 }, 0.5, 0);

            // 7. Color-splat + keyword override on r/g/b parameter triple.
            try
            {
                var splatReg = new EffectRegistry();
                splatReg.Register(JsonValue.Parse(
                    "{\"name\":\"RGB Probe\",\"namespace\":\"synth\",\"func\":\"rgbProbe\",\"starter\":true," +
                    "\"globals\":{\"r\":{\"type\":\"float\",\"default\":0,\"uniform\":\"r\"}," +
                    "\"g\":{\"type\":\"float\",\"default\":0,\"uniform\":\"g\"}," +
                    "\"b\":{\"type\":\"float\",\"default\":0,\"uniform\":\"b\"}}," +
                    "\"passes\":[{\"name\":\"main\",\"program\":\"rgbProbe\",\"inputs\":{},\"outputs\":{\"color\":\"outputTex\"}}],\"textures\":{}}"));
                string splatSrc = "search synth\nrgbProbe(#804020, r: 0.25).write(o0)\nrender(o0)\n";
                var splatVal = Validator.Validate(Parser.Parse(Lexer.Lex(splatSrc), splatReg), splatReg);
                Check(splatVal.Diagnostics.Count == 0, "color-splat with keyword r override validates with 0 diagnostics");
                RenderGraph sg = DslCompiler.Compile(splatSrc, splatReg);
                Pass sp = sg.Passes[0];
                Check(Math.Abs(sp.Uniforms["r"].Number - 0.25) <= 1e-12 &&
                      Math.Abs(sp.Uniforms["g"].Number - (0x40 / 255.0)) <= 1e-6 &&
                      Math.Abs(sp.Uniforms["b"].Number - (0x20 / 255.0)) <= 1e-6,
                    "color-splat rgbProbe(#804020, r: 0.25) overrides r and keeps splatted g and b");
            }
            catch (Exception ex)
            {
                Check(false, "color-splat mixed override threw " + ex.GetType().Name + ": " + ex.Message);
            }

            // 8. 'from' still rejects mixed named arguments with P007.
            CheckError("from(synth, solid(), a: 1)", "'from' does not support named arguments at line 2 col 13");
        }

        private static void TestRawEnum()
        {
            EnumNode raw = Enums.Std.Get("audioBand").Children.Get("raw");
            Check(raw != null && raw.HasValue && raw.Value == 4, "audioBand.raw == 4");
        }

        private static void TestOwnChoicePrecedence()
        {
            var registry = ProbeRegistry();
            registry.Register(JsonValue.Parse(
                "{\"name\":\"Choice Probe\",\"namespace\":\"synth\",\"func\":\"choiceProbe\",\"starter\":true," +
                "\"globals\":{\"geometry\":{\"type\":\"int\",\"default\":0,\"uniform\":\"geometry\",\"choices\":{\"seed\":4}}," +
                "\"channel\":{\"type\":\"member\",\"default\":\"channel.r\",\"uniform\":\"channel\",\"enum\":\"channel\"}}," +
                "\"passes\":[{\"name\":\"render\",\"program\":\"choiceProbe\",\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            try
            {
                RenderGraph graph = DslCompiler.Compile(
                    "search synth\nchoiceProbe(geometry: seed, channel: a).write(o0)\nrender(o0)\n", registry);
                Check(graph.Passes[0].Uniforms["geometry"].Number == 4, "own inline choice seed wins over state seed");
                Check(graph.Passes[0].Uniforms["channel"].Number == 3, "own enum choice a wins over state a");
            }
            catch (Exception e) { Check(false, "own choice precedence: " + e.Message); }
        }

        private static void TestClonePreservesSelectors()
        {
            // Clone is an instance method (it propagates the readsBeforeLet marker);
            // build a Validator directly for the reflection probe.
            var validator = (Validator)Activator.CreateInstance(typeof(Validator),
                BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { null }, null);
            MethodInfo clone = typeof(Validator).GetMethod(
                "Clone", BindingFlags.NonPublic | BindingFlags.Instance);
            var midi = new MidiNode
            {
                Channel = new NumberNode { Value = 1 },
                Name = new StringNode { Value = "Controller" },
                Id = new StringNode { Value = "port-a" },
            };
            var audio = new AudioNode
            {
                Band = new MemberNode { Path = new System.Collections.Generic.List<string> { "audioBand", "raw" } },
                Channel = new NumberNode { Value = 2 },
                Name = new StringNode { Value = "Interface" },
                Id = new StringNode { Value = "device-b" },
            };

            var midiClone = (MidiNode)clone.Invoke(validator, new object[] { midi });
            var audioClone = (AudioNode)clone.Invoke(validator, new object[] { audio });

            Check(((StringNode)midiClone.Name).Value == "Controller", "cloned MIDI name selector");
            Check(((StringNode)midiClone.Id).Value == "port-a", "cloned MIDI id selector");
            Check(((NumberNode)audioClone.Channel).Value == 2, "cloned audio channel selector");
            Check(((StringNode)audioClone.Name).Value == "Interface", "cloned audio name selector");
            Check(((StringNode)audioClone.Id).Value == "device-b", "cloned audio id selector");
        }

        private static void TestNestedAutomationCompiler()
        {
            RenderGraph graph = CompileProbe(
                "let rate = midi(channel: 2, mode: midiMode.gateVelocity, " +
                "name: \"Controller\\nA\", id: 'port\\'a')\n" +
                "let floor = audio(band: audioBand.raw)\n" +
                "let carrier = osc(type: oscKind.saw, min: floor, speed: rate)\n" +
                "automationProbe(amount: carrier).write(o0)");
            JsonValue carrier = graph.Passes[0].Uniforms["amount"].Object;
            JsonValue speed = carrier.Get("speed");
            JsonValue floor = carrier.Get("min");

            Check(carrier.Get("type").AsString == "Oscillator", "outer oscillator compiled");
            Check(speed.Get("type").AsString == "Midi", "nested MIDI speed compiled");
            Check(floor.Get("type").AsString == "Audio", "nested audio bound compiled");
            Check(speed.Get("name").AsString == "Controller\nA", "MIDI name escape decoded");
            Check(speed.Get("id").AsString == "port'a", "single-quoted MIDI id escape decoded");
            Check(speed.Get("_varRef").AsString == "rate", "nested MIDI variable identity preserved");
            Check(floor.Get("_varRef").AsString == "floor", "nested audio variable identity preserved");
            Check(carrier.Get("_varRef").AsString == "carrier", "outer variable identity preserved");
            Check(carrier.Get("_ast")?.Get("type")?.AsString == "Oscillator", "outer automation AST preserved");
            Check(speed.Get("_ast")?.Get("loc")?.Get("line")?.AsNumber == 2,
                "nested automation source location preserved");

            string json = DslCompiler.ToNormalizedJson(graph);
            Check(json.Contains("\"amount\":{\"type\":\"Oscillator\""),
                "automation object survives normalized graph serialization");
            Check(json.Contains("\"_varRef\":\"rate\""),
                "normalized graph preserves nested variable identity");
        }

        private static void TestAutomationCycleAndDepthGuards()
        {
            EffectRegistry reg = ProbeRegistry();
            ProgramNode cycleAst = Parser.Parse(Lexer.Lex(
                "search synth\n" +
                "let a = osc(speed: b)\n" +
                "let b = osc(speed: a)\n" +
                "automationProbe(amount: b).write(o0)\n"), reg);
            ValidateResult cycle = Validator.Validate(cycleAst, reg);
            Check(cycle.Diagnostics.Exists(d => d.Message.Contains("Automation cycle detected")),
                "automation cycle diagnosed without recursion");

            string source = "search synth\nlet rate9 = osc()\n";
            for (int n = 8; n >= 1; n--)
                source += "let rate" + n + " = osc(speed: rate" + (n + 1) + ")\n";
            source += "let carrier = osc(speed: rate1)\n" +
                "automationProbe(amount: carrier).write(o0)\n";
            ValidateResult deep = Validator.Validate(Parser.Parse(Lexer.Lex(source), reg), reg);
            Check(deep.Diagnostics.Exists(d => d.Message.Contains("maximum depth of 8")),
                "automation nesting beyond eight levels diagnosed");
        }

        private static void TestNestedAutomationRuntime()
        {
            JsonValue value = CompileProbe(
                "let rate = osc(type: oscKind.sine)\n" +
                "let carrier = osc(type: oscKind.saw, speed: rate)\n" +
                "automationProbe(amount: carrier).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            var consumer = new UniformSpec { Min = 10, Max = 20 };
            double first = Automation.Evaluate(value, 0.61, consumer, null, null, 1000);
            double repeated = Automation.Evaluate(value, 0.61, consumer, null, null, 1000);
            Check(double.IsFinite(first), "nested oscillator result is finite");
            Check(first == repeated, "nested oscillator seeking is deterministic");
            Check(first >= 10 && first <= 20, "nested oscillator scales to consumer range");

            double quarter = Automation.Evaluate(value, 0.25, null, null, null, 1000);
            double threeQuarter = Automation.Evaluate(value, 0.75, null, null, null, 1000);
            CheckApprox(quarter, PositiveModulo(-20 / (Math.PI * 2), 1), 1e-9,
                "nested sine rate integrates through negative motion");
            CheckApprox(threeQuarter, PositiveModulo(20 / (Math.PI * 2), 1), 1e-9,
                "nested sine rate integrates through positive motion");

            JsonValue midiCarrier = CompileProbe(
                "let rate = midi(channel: 1, mode: midiMode.gateVelocity)\n" +
                "let carrier = osc(type: oscKind.saw, speed: rate)\n" +
                "automationProbe(amount: carrier).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            var midi = new MidiState();
            midi.GetChannel(1).Gate = 1;
            midi.GetChannel(1).Velocity = 127;
            CheckApprox(Automation.Evaluate(midiCarrier, 0.0125, null, midi, null, 1000),
                0.25, 1e-9, "MIDI can drive oscillator rate forward");
            midi.GetChannel(1).Velocity = 0;
            CheckApprox(Automation.Evaluate(midiCarrier, 0.0125, null, midi, null, 1000),
                0.75, 1e-9, "MIDI can drive oscillator rate backward");

            JsonValue audioCarrier = CompileProbe(
                "let rate = audio(band: audioBand.raw)\n" +
                "let carrier = osc(type: oscKind.saw, speed: rate)\n" +
                "automationProbe(amount: carrier).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            var audio = new AudioState();
            audio.SetRaw(1);
            CheckApprox(Automation.Evaluate(audioCarrier, 0.0125, null, null, audio, 1000),
                0.25, 1e-9, "audio can drive oscillator rate forward");
            audio.SetRaw(-1);
            CheckApprox(Automation.Evaluate(audioCarrier, 0.0125, null, null, audio, 1000),
                0.75, 1e-9, "audio can drive oscillator rate backward");

            JsonValue dynamicRange = CompileProbe(
                "let shape = osc(type: oscKind.sine)\n" +
                "let rate = midi(channel: 1, mode: midiMode.gateVelocity, " +
                "min: shape, max: shape)\n" +
                "let carrier = osc(type: oscKind.saw, speed: rate)\n" +
                "automationProbe(amount: carrier).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            CheckApprox(Automation.Evaluate(dynamicRange, 0.25, null,
                    new MidiState(), null, 1000),
                PositiveModulo(-20 / (Math.PI * 2), 1), 1e-8,
                "dynamic MIDI ranges are integrated instead of endpoint-sampled");
        }

        private static void TestExternalInputSelection()
        {
            JsonValue selectedMidi = CompileProbe(
                "automationProbe(amount: midi(channel: 1, mode: midiMode.gateVelocity, " +
                "name: \"Controller\", id: \"port-a\")).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            var midi = new MidiState();
            midi.GetChannel(1).Gate = 1;
            midi.GetChannel(1).Velocity = 127;
            MidiState port = midi.RegisterPort("port-a", "Controller");
            port.GetChannel(1).Gate = 1;
            port.GetChannel(1).Key = 64;
            port.GetChannel(1).Velocity = 64;
            CheckApprox(Automation.Evaluate(selectedMidi, 0, null, midi, null, 1000),
                64.0 / 127.0, 1e-9, "MIDI id selects isolated port state");

            JsonValue selectedAudio = CompileProbe(
                "automationProbe(amount: audio(band: audioBand.mid, channel: 2, " +
                "name: \"Interface\", id: \"device-b\")).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            var audio = new AudioState();
            audio.Mid = 0.9;
            audio.RegisterDevice("device-b", "Interface", 2);
            audio.SetChannelValues("device-b", 2, 0.1, 0.4, 0.8, 0.5);
            CheckApprox(Automation.Evaluate(selectedAudio, 0, null, null, audio, 1000),
                0.4, 1e-9, "audio id and channel select isolated device state");

            midi.RegisterPort("port-b", "Controller").GetChannel(1).Key = 127;
            JsonValue nameOnlyMidi = CompileProbe(
                "automationProbe(amount: midi(channel: 1, mode: midiMode.noteChange, " +
                "name: \"Controller\")).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            CheckApprox(Automation.Evaluate(nameOnlyMidi, 0, null, midi, null, 1000),
                0, 0, "ambiguous MIDI names fail closed");

            audio.RegisterDevice("device-c", "Interface", 2);
            audio.SetChannelValues("device-c", 2, mid: 0.7);
            JsonValue nameOnlyAudio = CompileProbe(
                "automationProbe(amount: audio(band: audioBand.mid, channel: 2, " +
                "name: \"Interface\")).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            CheckApprox(Automation.Evaluate(nameOnlyAudio, 0, null, null, audio, 1000),
                0, 0, "ambiguous audio names fail closed");

            audio.SetChannelValues("device-b", 2, raw: 0.75);
            audio.SetDeviceRawUnavailable("device-b");
            JsonValue rawAudio = CompileProbe(
                "automationProbe(amount: audio(band: audioBand.raw, channel: 2, " +
                "name: \"Interface\", id: \"device-b\")).write(o0)")
                .Passes[0].Uniforms["amount"].Object;
            CheckApprox(Automation.Evaluate(rawAudio, 0, null, null, audio, 1000),
                0, 0, "selected raw audio reports unavailable capture");
        }

        private static void TestAutomatedRepeatCount()
        {
            Pass pass = CompileProbe(
                "automationProbe(amount: osc(type: oscKind.sine)).write(o0)")
                .Passes[0];
            pass.Uniforms["iterations"] = pass.Uniforms["amount"];
            pass.UniformSpecs["iterations"] = new UniformSpec { Min = 1, Max = 8 };
            pass.Repeat = Repeat.FromUniform("iterations");

            Check(Automation.ResolveRepeatCount(pass, 0.5, null, null, null, 1000) == 8,
                "automation resolves before pass repeat count");
            Check(Automation.ResolveRepeatCount(pass, 0.5, _ => 3, null, null, 1000) == 3,
                "live global value overrides automated repeat count");
        }

        private static void TestNestedAudioRequirements()
        {
            RenderGraph graph = CompileProbe(
                "let selected = audio(band: audioBand.raw, channel: 2, " +
                "name: \"Interface\", id: \"device-b\")\n" +
                "let legacy = audio(band: audioBand.low)\n" +
                "let carrier = osc(min: selected, max: legacy)\n" +
                "automationProbe(amount: carrier).write(o0)");
            AudioInputRequirements req = Automation.GetAudioInputRequirements(graph.Passes);
            Check(req.NeedsLegacy, "nested legacy audio capture discovered");
            Check(!req.NeedsLegacyRaw, "legacy low-band capture does not request raw samples");
            Check(req.Selected.Count == 1, "nested selected audio capture deduplicated");
            Check(req.Selected[0].Id == "device-b" && req.Selected[0].Name == "Interface" &&
                req.Selected[0].Channel == 2 && req.Selected[0].NeedsRaw,
                "nested selected raw-audio requirement preserved");
        }

        private static void TestInvalidAudioDoesNotCaptureNestedInput()
        {
            JsonValue inner = JsonValue.Parse(
                "{\"type\":\"Audio\",\"band\":0,\"min\":0,\"max\":1," +
                "\"channel\":1,\"name\":\"Inner Interface\",\"id\":\"inner-id\"}");
            JsonValue invalidOuter = JsonValue.Parse(
                "{\"type\":\"Audio\",\"band\":0,\"min\":0,\"max\":1,\"_invalid\":true}");
            invalidOuter.AsObject["min"] = inner;
            var pass = new Pass();
            pass.Uniforms["amount"] = UniformValue.OfObject(invalidOuter);
            AudioInputRequirements req = Automation.GetAudioInputRequirements(
                new[] { pass });

            var audio = new AudioState();
            audio.RegisterDevice("inner-id", "Inner Interface", 1);
            audio.SetChannelValues("inner-id", 1, low: 0.8);
            Check(req.Selected.Count == 0,
                "invalid outer audio does not request nested capture");
            CheckApprox(Automation.Evaluate(invalidOuter, 0.5, null, null, audio, 1000),
                0, 0, "invalid outer audio with automated min fails closed");
        }

        private static void TestAudioTaggedEffectRequirements()
        {
            var registry = new EffectRegistry();
            registry.Register(JsonValue.Parse(
                "{\"name\":\"Audio Meter\",\"namespace\":\"user\"," +
                "\"func\":\"audioMeter\",\"starter\":true,\"tags\":[\"audio\"]," +
                "\"globals\":{},\"passes\":[{\"name\":\"render\"," +
                "\"program\":\"audioMeter\",\"inputs\":{},\"outputs\":{" +
                "\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            RenderGraph graph = DslCompiler.Compile(
                "search user\naudioMeter().write(o0)\nrender(o0)\n", registry);
            AudioInputRequirements req = Automation.GetAudioInputRequirements(graph.Passes);
            Check(req.NeedsLegacy,
                "custom audio-tagged effects request legacy capture without audio() uniforms");

            RenderGraph precompiled = GraphLoader.FromJson(
                "{\"passes\":[{\"effectKey\":\"synth.scope\"," +
                "\"namespace\":\"synth\",\"func\":\"scope\",\"uniforms\":{}}]}");
            req = Automation.GetAudioInputRequirements(precompiled.Passes);
            Check(req.NeedsLegacy,
                "precompiled bundled audio effect retains capture metadata without a registry");
        }

        private static void TestChainedVariableAlias()
        {
            try
            {
                var reg = new EffectRegistry();
                reg.Register(JsonValue.Parse(
                    "{\"name\":\"Noise\",\"namespace\":\"synth\"," +
                    "\"func\":\"noise\",\"starter\":true,\"globals\":{}," +
                    "\"passes\":[{\"name\":\"render\",\"program\":\"noise\"," +
                    "\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
                reg.Register(JsonValue.Parse(
                    "{\"name\":\"Rotate\",\"namespace\":\"filter\"," +
                    "\"func\":\"rotate\",\"starter\":false,\"globals\":{" +
                    "\"angle\":{\"type\":\"float\",\"default\":0,\"uniform\":\"angle\"}," +
                    "\"speed\":{\"type\":\"float\",\"default\":0,\"uniform\":\"speed\"}}," +
                    "\"passes\":[{\"name\":\"render\",\"program\":\"rotate\"," +
                    "\"inputs\":{\"tex\":\"inputTex\"},\"outputs\":{\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
                string source = "search synth, filter\nlet gen = noise()\nlet eff = rotate(1, 0.1)\ngen().eff().write(o0)\nrender(o0)\n";
                RenderGraph graph = DslCompiler.Compile(source, reg);
                Check(graph.Passes.Count == 3, "chained variable alias emits 3 passes");
                Check(graph.Passes[0].Id == "node_0_pass_0", "pass 0 is node_0_pass_0");
                Check(graph.Passes[1].Id == "node_1_pass_0", "pass 1 is node_1_pass_0");
                Check(graph.Passes[2].Id == "node_2_write_blit", "terminal pass is node_2_write_blit");
                Check(graph.Passes[2].Program == "blit", "terminal program is blit");
                Check(graph.Passes[2].PassType == PassType.Blit, "terminal passType is blit");
                Check(graph.Passes[2].Inputs.TryGetValue("src", out string src) && src == "node_1_out", "terminal read is node_1_out");
                Check(graph.Passes[2].Outputs.TryGetValue("color", out string color) && color == "global_o0", "terminal write is global_o0");
            }
            catch (Exception ex)
            {
                Check(false, "chained variable alias: " + ex.Message);
            }
        }

        private static void TestFilterAdjustAndExpiredEffects()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);

                // filter.adjust should be present and compile
                string source = "search synth, filter\nnoise().adjust(rotation: 45).write(o0)\nrender(o0)\n";
                RenderGraph graph = DslCompiler.Compile(source, reg);
                bool hasAdjust = false;
                foreach (var p in graph.Passes)
                {
                    if (p.EffectKey == "filter.adjust") hasAdjust = true;
                }
                Check(hasAdjust, "filter.adjust resolves in compiled graph");

                // expired effects: bc, colorspace, hs should produce Unknown effect error (diagnostic S001)
                string[] expired = { "bc", "colorspace", "hs" };
                foreach (string exp in expired)
                {
                    string badSource = "search synth, filter\nnoise()." + exp + "().write(o0)\nrender(o0)\n";
                    var tokens = Lexer.Lex(badSource);
                    var program = Parser.Parse(tokens, reg);
                    var result = Validator.Validate(program, reg);
                    bool hasUnknownDiagnostic = false;
                    foreach (var diag in result.Diagnostics)
                    {
                        if (diag.Code == "S001") hasUnknownDiagnostic = true;
                    }
                    Check(hasUnknownDiagnostic, "expired effect " + exp + " produces diagnostic S001");
                }
            }
            catch (Exception ex)
            {
                Check(false, "TestFilterAdjustAndExpiredEffects: " + ex.Message);
            }
        }

        // noisemaker@32d8d3e6: a behavior's base color memory falls back to the
        // same size as pointsEmit's state when the runtime cannot evaluate a
        // function-valued stateSize, so the two attachments of one agent pass
        // keep matching. Numeric and absent stateSize values are unchanged.
        private static void TestParticleBaseColorDefaults()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects", "points");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects", "points"));
                }
                string[] behaviors = { "attractor", "buddhabrot", "dla", "flock", "flow", "hydraulic", "lenia", "physarum", "physical" };
                foreach (string behavior in behaviors)
                {
                    string path = Path.Combine(effectsDir, behavior + ".json");
                    JsonValue def = JsonValue.Parse(File.ReadAllText(path));
                    JsonValue tex = def.Get("textures") != null ? def.Get("textures").Get("global_" + behavior + "_base_color") : null;
                    Check(tex != null, behavior + ": base color memory texture is present");
                    if (tex == null) continue;
                    foreach (string dim in new[] { "width", "height" })
                    {
                        JsonValue spec = tex.Get(dim);
                        Check(spec != null && spec.Kind == JsonKind.Object, behavior + ": base color " + dim + " is a dim spec");
                        if (spec == null || spec.Kind != JsonKind.Object) continue;
                        Check(spec.Has("param") && spec.Get("param").AsString == "stateSize",
                            behavior + ": base color " + dim + " reads stateSize");
                        Check(!spec.Has("inherit"),
                            behavior + ": base color " + dim + " declares no inherit flag (stateSize inheritance is unconditional)");
                        Check(spec.Has("default") && spec.Get("default").AsNumber == 256,
                            behavior + ": base color " + dim + " falls back to 256 like pointsEmit's state");
                    }
                }
            }
            catch (Exception ex)
            {
                Check(false, "TestParticleBaseColorDefaults: " + ex.Message);
            }
        }

        private static void TestRetiredParameterAliases()
        {
            var reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));
            var cases = new[]
            {
                (source: "search synth\nnoise(xScale: 4).write(o0)", argument: "xScale", expectsAlias: false),
                (source: "search synth\nnoise(xScale: 4, scaleX: 8).write(o0)", argument: "xScale", expectsAlias: false),
                (source: "search synth, mixer\nnoise().write(o0)\nread(o0).blendMode(mixAmt: 4).write(o1)", argument: "mixAmt", expectsAlias: false),
                (source: "search points, synth, render\nnoise().write(o1)\nperlin().pointsEmit().flow(fieldTex: read(o1)).pointsRender().write(o0)\nrender(o0)", argument: "fieldTex", expectsAlias: true),
                (source: "search points, synth, render\nnoise().write(o1)\nperlin().pointsEmit().flow(fieldTex: read(o1), heightTex: read(o1)).pointsRender().write(o0)\nrender(o0)", argument: "fieldTex", expectsAlias: true),
                (source: "search points, synth, render\nsolid().write(o1)\nperlin().pointsEmit().dla(fieldTex: read(o1)).pointsRender().write(o0)\nrender(o0)", argument: "fieldTex", expectsAlias: true),
                (source: "search points, synth, render\nsolid().write(o1)\nperlin().pointsEmit().physarum(fieldTex: read(o1)).pointsRender().write(o0)\nrender(o0)", argument: "fieldTex", expectsAlias: true),
            };
            foreach (var item in cases)
            {
                var result = Validator.Validate(Parser.Parse(Lexer.Lex(item.source), reg), reg);
                bool unknown = false;
                bool aliasWarning = false;
                foreach (var diagnostic in result.Diagnostics)
                {
                    if (diagnostic.Code == "S001" && diagnostic.Message.Contains(item.argument)) unknown = true;
                    if (diagnostic.Code == "S007") aliasWarning = true;
                }
                Check(item.expectsAlias ? !unknown : unknown, "retired argument " + item.argument + " S001 status");
                Check(item.expectsAlias ? aliasWarning : !aliasWarning, "retired argument " + item.argument + " S007 status");
            }
            try
            {
                var graph = DslCompiler.Compile("search synth, mixer\nnoise(scaleX: 4).write(o0)\nread(o0).blendMode(mix: 8).write(o1)", reg);
                var noise = graph.Passes.Find(pass => pass.EffectKey == "synth.noise");
                var blend = graph.Passes.Find(pass => pass.EffectKey == "mixer.blendMode");
                Check(noise != null && noise.Uniforms["scaleX"].Number == 4, "canonical scaleX reaches the render graph");
                Check(blend != null && blend.Uniforms["mixAmt"].Number == 8, "canonical mix reaches the render graph");
            }
            catch (Exception ex) { Check(false, "canonical parameter compilation: " + ex.Message); }

            foreach (string aliases in new[] { "{}", "{\"xScale\":\"scaleX\"}" })
            {
                var portable = new EffectRegistry();
                bool rejected = false;
                try
                {
                    portable.Register(JsonValue.Parse("{\"name\":\"Alias probe\",\"namespace\":\"user\",\"func\":\"aliasProbe\",\"paramAliases\":" + aliases + ",\"globals\":{},\"passes\":[]}"));
                }
                catch (ArgumentException ex) { rejected = ex.Message.Contains("paramAliases"); }
                Check(!rejected, "definition parameter alias metadata is accepted: " + aliases);
                Check(portable.GetEffect("user.aliasProbe") != null, "accepted alias metadata registers a complete effect: " + aliases);
            }
        }

        private static void TestOutputSurfaceRangeEnforcement()
        {
            try
            {
                // valid boundaries
                var toks = Lexer.Lex("o0 o7 s3 output0");
                Check(toks.Count == 5, "token count for boundary test");
                Check(toks[0].Type == TokenType.OUTPUT_REF && toks[0].Lexeme == "o0", "o0 is OUTPUT_REF");
                Check(toks[1].Type == TokenType.OUTPUT_REF && toks[1].Lexeme == "o7", "o7 is OUTPUT_REF");
                Check(toks[2].Type == TokenType.SOURCE_REF && toks[2].Lexeme == "s3", "s3 is SOURCE_REF");

                // out-of-range references throw DslSyntaxError
                var cases = new (string src, string expected)[]
                {
                    ("render(o8)", "Output surface reference 'o8' is out of range; expected o0-o7 at line 1 col 8"),
                    ("read(o99).write(o0)", "Output surface reference 'o99' is out of range; expected o0-o7 at line 1 col 6"),
                    ("read(o0).write(o10)", "Output surface reference 'o10' is out of range; expected o0-o7 at line 1 col 16"),
                };
                foreach (var (src, expected) in cases)
                {
                    bool threw = false;
                    try
                    {
                        Lexer.Lex(src);
                    }
                    catch (DslSyntaxError ex)
                    {
                        threw = true;
                        Check(ex.Message == expected, "error message for " + src + " matches: " + ex.Message);
                    }
                    Check(threw, "syntax error thrown for " + src);
                }

                // member segments foo.o8 and foo.o99 are allowed
                var memberToks = Lexer.Lex("foo.o0 foo.o7 foo.o8 foo.o99");
                var outputRefs = new System.Collections.Generic.List<string>();
                foreach (var t in memberToks)
                {
                    if (t.Type == TokenType.OUTPUT_REF) outputRefs.Add(t.Lexeme);
                }
                Check(outputRefs.Count == 4 && outputRefs[0] == "o0" && outputRefs[1] == "o7" && outputRefs[2] == "o8" && outputRefs[3] == "o99",
                    "member segments allow o8/o99");

                // other surface reference families preserve multi-digit numbers
                var otherToks = Lexer.Lex("s99 vol99 geo99 xyz99 vel99 rgba99 mesh99");
                Check(otherToks.Count == 8, "7 ref tokens + EOF");
                Check(otherToks[0].Type == TokenType.SOURCE_REF && otherToks[0].Lexeme == "s99", "s99");
                Check(otherToks[1].Type == TokenType.VOL_REF && otherToks[1].Lexeme == "vol99", "vol99");
                Check(otherToks[2].Type == TokenType.GEO_REF && otherToks[2].Lexeme == "geo99", "geo99");
                Check(otherToks[3].Type == TokenType.XYZ_REF && otherToks[3].Lexeme == "xyz99", "xyz99");
                Check(otherToks[4].Type == TokenType.VEL_REF && otherToks[4].Lexeme == "vel99", "vel99");
                Check(otherToks[5].Type == TokenType.RGBA_REF && otherToks[5].Lexeme == "rgba99", "rgba99");
                Check(otherToks[6].Type == TokenType.MESH_REF && otherToks[6].Lexeme == "mesh99", "mesh99");
            }
            catch (Exception ex)
            {
                Check(false, "TestOutputSurfaceRangeEnforcement: " + ex.Message);
            }
        }

        private static void TestHlslIncludeDirectivesResolve()
        {
            try
            {
                string packageDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl");
                if (!Directory.Exists(packageDir))
                {
                    packageDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl"));
                }
                string[] hlslFiles = Directory.GetFiles(packageDir, "*.hlsl", SearchOption.AllDirectories);
                string[] shaderFiles = Directory.GetFiles(packageDir, "*.shader", SearchOption.AllDirectories);
                var allFiles = new System.Collections.Generic.List<string>(hlslFiles);
                allFiles.AddRange(shaderFiles);

                int checkedIncludes = 0;
                foreach (string file in allFiles)
                {
                    string fileDir = Path.GetDirectoryName(file);
                    string[] lines = File.ReadAllLines(file);
                    foreach (string rawLine in lines)
                    {
                        string line = rawLine.Trim();
                        if (!line.StartsWith("#include")) continue;
                        int firstQuote = line.IndexOf('"');
                        int lastQuote = line.LastIndexOf('"');
                        if (firstQuote >= 0 && lastQuote > firstQuote)
                        {
                            string relPath = line.Substring(firstQuote + 1, lastQuote - firstQuote - 1);
                            if (relPath.StartsWith("Packages/") || relPath.StartsWith("Unity") || !relPath.Contains("/"))
                                continue;
                            string fullTarget = Path.GetFullPath(Path.Combine(fileDir, relPath));
                            Check(File.Exists(fullTarget), "include in " + Path.GetFileName(file) + " resolves to: " + relPath);
                            checkedIncludes++;
                        }
                    }
                }
                Check(checkedIncludes > 0, "verified " + checkedIncludes + " relative HLSL include directives");
            }
            catch (Exception ex)
            {
                Check(false, "TestHlslIncludeDirectivesResolve: " + ex.Message);
            }
        }

        private static void TestDiagnosticSourceColumnsAndLocations()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);
                string source = "search synth\n  read(123).write(o0)";
                var program = Parser.Parse(Lexer.Lex(source), reg);
                var result = Validator.Validate(program, reg);
                Check(result.Diagnostics.Count >= 2, "has at least 2 diagnostics for read(123).write(o0)");
                var readDiag = result.Diagnostics[0];
                Check(readDiag.Code == "S001", "first diag is S001");
                Check(readDiag.Location != null, "first diag has location");
                Check(readDiag.Location.Line == 2 && readDiag.Location.Column == 3,
                    $"read diag location line 2 col 3 (got {readDiag.Location?.Line}, {readDiag.Location?.Column})");
                Check(readDiag.Location.ToString() == "(2:3)", "diagnostic location ToString formatting");
                Check(readDiag.Line == 2 && readDiag.Column == 3, "read diag flat line/column match");

                var writeDiag = result.Diagnostics[1];
                Check(writeDiag.Code == "S005", "second diag is S005");
                Check(writeDiag.Location != null, "second diag has location");
                Check(writeDiag.Location.Line == 2 && writeDiag.Location.Column == 13,
                    $"write diag location line 2 col 13 (got {writeDiag.Location?.Line}, {writeDiag.Location?.Column})");

                // Test explicit LocColumn override on AST node
                var chainStmt = (ChainStatementNode)program.Plans[0];
                chainStmt.Chain[0].LocColumn = 9;
                var result2 = Validator.Validate(program, reg);
                Check(result2.Diagnostics[0].Column == 9, "diag column overridden to 9");
                Check(result2.Diagnostics[0].Location != null && result2.Diagnostics[0].Location.Column == 9,
                    "diag location column overridden to 9");

                // Test unlocated node does not invent location
                string missingSource = "search synth\n  missing().write(o0)";
                var missingProg = Parser.Parse(Lexer.Lex(missingSource), reg);
                var missingResult = Validator.Validate(missingProg, reg);
                Diagnostic missingDiag = null;
                foreach (var d in missingResult.Diagnostics)
                {
                    if (d.Identifier == "missing") { missingDiag = d; break; }
                }
                Check(missingDiag != null, "missing diagnostic found");
                Check(missingDiag.Code == "S001", "missing diagnostic code S001");
                Check(missingDiag.Location == null, "unlocated diagnostic has no Location");
                Check(missingDiag.Line == null, "unlocated diagnostic has no Line");
                Check(missingDiag.Column == null, "unlocated diagnostic has no Column");
            }
            catch (Exception ex)
            {
                Check(false, "TestDiagnosticSourceColumnsAndLocations: " + ex.Message);
            }
        }

        private static void TestLetOrderReadsBeforeLet()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);
                // A statement that reads a let declared later gets S003 "Variable used
                // before assignment" at the identifier, with its source location
                // (upstream validator.js reportReadsBeforeLet). The generic
                // surface-argument S003 for the same identifier is suppressed.
                string source = "search synth\nnoise(scaleX: x).write(o0)\nlet x = 20";
                var program = Parser.Parse(Lexer.Lex(source), reg);
                var result = Validator.Validate(program, reg);
                Diagnostic readDiag = null;
                int s003Count = 0;
                foreach (var d in result.Diagnostics)
                {
                    if (d.Code != "S003") continue;
                    s003Count++;
                    if (readDiag == null) readDiag = d;
                }
                Check(s003Count == 1, "read before let yields exactly one S003 (got " + s003Count + ")");
                Check(readDiag != null && readDiag.Identifier == "x", "S003 identifier is x");
                Check(readDiag != null && readDiag.Message == "Variable used before assignment: 'x'",
                    "S003 message is the read-before-assignment one (got " + (readDiag != null ? readDiag.Message : "null") + ")");
                Check(readDiag != null && readDiag.Location != null && readDiag.Location.Line == 2 && readDiag.Location.Column == 15,
                    "S003 location is the identifier (got line " + (readDiag != null && readDiag.Location != null ? readDiag.Location.Line.ToString() : "none")
                    + " col " + (readDiag != null && readDiag.Location != null ? readDiag.Location.Column.ToString() : "none") + ")");
                foreach (var d in result.Diagnostics)
                    Check(!(d.Message != null && d.Message.Contains("Undefined variable")),
                        "generic undefined-variable S003 for the same identifier is suppressed");

                // Side effect 1: the identifier position stays private. The public
                // AST (and therefore the _ast JSON via AddNodeMetadata) carries no
                // loc for identifiers; upstream stores position non-enumerably.
                var chainStmt = (ChainStatementNode)program.Plans[0];
                var noiseCall = (CallNode)chainStmt.Chain[0];
                var xIdent = (IdentNode)noiseCall.Kwargs.Get("scaleX");
                Check(xIdent.LocLine == null && xIdent.LocCol == null,
                    "public Ident node carries no location (LocLine/LocCol null)");

                // Side effect 2: diagnostics on identifiers other than the
                // read-before-let S003 get no location (upstream pushDiag reads no
                // position for them). An undefined identifier in a numeric argument
                // produces the default-message S003 without a location.
                string plainSource = "search synth\nnoise(scaleX: y).write(o0)";
                var plainProgram = Parser.Parse(Lexer.Lex(plainSource), reg);
                var plainResult = Validator.Validate(plainProgram, reg);
                Diagnostic plainDiag = null;
                foreach (var d in plainResult.Diagnostics)
                {
                    if (d.Code == "S003" && d.Identifier == "y") { plainDiag = d; break; }
                }
                Check(plainDiag != null, "undefined non-let identifier still diagnosed S003");
                Check(plainDiag != null && plainDiag.Message == "Variable used before assignment: 'y'",
                    "undefined non-let identifier keeps the default-message S003 (got " + (plainDiag != null ? plainDiag.Message : "null") + ")");
                Check(plainDiag != null && plainDiag.Location == null && plainDiag.Line == null && plainDiag.Column == null,
                    "generic identifier S003 carries no location");
            }
            catch (Exception ex)
            {
                Check(false, "TestLetOrderReadsBeforeLet: " + ex.Message);
            }
        }

        private static void TestLetReassignmentOrder()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);
                // A later let reassigns a name that an earlier statement used: each
                // statement sees the lets written before it and the latest assignment
                // of a name wins, so no read-before-assignment S003 is reported.
                string source = "search synth\nlet x = 10\nnoise(scaleX: x).write(o0)\nlet x = 20\nnoise(scaleX: x).write(o1)";
                var program = Parser.Parse(Lexer.Lex(source), reg);
                var result = Validator.Validate(program, reg);
                int s003Count = 0;
                foreach (var d in result.Diagnostics)
                {
                    if (d.Code == "S003") s003Count++;
                }
                Check(s003Count == 0, "reads of a reassigned name compile without S003 (got " + s003Count + ")");
                Check(result.Plans.Count == 2, "both plans compile (got " + result.Plans.Count + ")");
            }
            catch (Exception ex)
            {
                Check(false, "TestLetReassignmentOrder: " + ex.Message);
            }
        }

        private static void TestStructuredLexerDiagnostics()
        {
            try
            {
                var cases = new (string name, string source, string code, string message, int line, int column, int start, int end)[]
                {
                    (
                        "unexpected character after CRLF, tab, and UTF-16 text",
                        "// 😀\r\n\t@",
                        "L001",
                        "Unexpected character '@' at line 2 col 2",
                        2, 2, 8, 9
                    ),
                    (
                        "unterminated double-quoted string at EOF",
                        "\"abc",
                        "L002",
                        "Unterminated string literal at line 1 col 1",
                        1, 1, 0, 4
                    ),
                    (
                        "unterminated single-quoted string at LF",
                        " 'abc\nnext",
                        "L002",
                        "Unterminated string literal at line 1 col 2",
                        1, 2, 1, 5
                    ),
                    (
                        "unterminated triple-quoted string across lines",
                        "\n  \"\"\"a\nb",
                        "L002",
                        "Unterminated triple-quoted string at line 2 col 3",
                        2, 3, 3, 9
                    ),
                    (
                        "unterminated block comment across lines",
                        "\n /* a\nb",
                        "L003",
                        "Unterminated comment at line 2 col 2",
                        2, 2, 2, 8
                    ),
                    (
                        "out-of-range output reference",
                        "search synth\nrender(o99)",
                        "L004",
                        "Output surface reference 'o99' is out of range; expected o0-o7 at line 2 col 8",
                        2, 8, 20, 23
                    ),
                    (
                        "UTF-16 columns after a string",
                        "\"😀\" @",
                        "L001",
                        "Unexpected character '@' at line 1 col 6",
                        1, 6, 5, 6
                    ),
                    (
                        "source coordinates after a multiline function token",
                        "() => (1\n + 2), @",
                        "L001",
                        "Unexpected character '@' at line 2 col 8",
                        2, 8, 16, 17
                    ),
                    (
                        "source coordinates after an escaped LF in a string",
                        "\"a\\\nb\" @",
                        "L001",
                        "Unexpected character '@' at line 2 col 4",
                        2, 4, 7, 8
                    )
                };

                foreach (var tc in cases)
                {
                    // Test direct Lexer.Lex
                    try
                    {
                        Lexer.Lex(tc.source);
                        Check(false, $"{tc.name}: expected DslSyntaxError from Lexer.Lex");
                    }
                    catch (DslSyntaxError ex)
                    {
                        Check(ex.Message == tc.message, $"{tc.name}: message matches (expected '{tc.message}', got '{ex.Message}')");
                        Check(ex.Diagnostic != null, $"{tc.name}: diagnostic payload present");
                        if (ex.Diagnostic != null)
                        {
                            var d = ex.Diagnostic;
                            Check(d.Code == tc.code, $"{tc.name}: code {tc.code} (got {d.Code})");
                            Check(d.Stage == "lexer", $"{tc.name}: stage lexer (got {d.Stage})");
                            Check(d.Severity == DiagnosticSeverity.Error, $"{tc.name}: severity Error");
                            Check(d.SeverityString == "error", $"{tc.name}: severityString error");
                            Check(d.Message == tc.message, $"{tc.name}: diag message matches");
                            Check(d.Location != null, $"{tc.name}: location present");
                            if (d.Location != null)
                            {
                                Check(d.Location.Line == tc.line && d.Location.Column == tc.column,
                                    $"{tc.name}: location ({tc.line}:{tc.column}) (got ({d.Location.Line}:{d.Location.Column}))");
                            }
                            Check(d.Span != null, $"{tc.name}: span present");
                            if (d.Span != null)
                            {
                                Check(d.Span.Start == tc.start && d.Span.End == tc.end,
                                    $"{tc.name}: span ({tc.start}:{tc.end}) (got ({d.Span.Start}:{d.Span.End}))");
                                Check(d.Span.ToString() == $"({tc.start}:{tc.end})",
                                    $"{tc.name}: span ToString ({tc.start}:{tc.end})");
                            }
                        }
                    }

                    // Test via DslCompiler.Compile (should propagate DslSyntaxError)
                    try
                    {
                        DslCompiler.Compile(tc.source, new EffectRegistry());
                        Check(false, $"{tc.name}: expected DslSyntaxError from DslCompiler.Compile");
                    }
                    catch (DslSyntaxError ex)
                    {
                        Check(ex.Diagnostic != null && ex.Diagnostic.Code == tc.code,
                            $"{tc.name}: compiler propagated DslSyntaxError with code {tc.code}");
                    }
                    catch (Exception ex)
                    {
                        Check(false, $"{tc.name}: unexpected exception type {ex.GetType().Name}");
                    }
                }

                // Successful token stream unchanged
                var tokens = Lexer.Lex("/*x*/\nfoo.o99 \"😀\"");
                Check(tokens.Count == 6, "tokens count is 6");
                Check(tokens[0].Type == TokenType.COMMENT && tokens[0].Lexeme == "/*x*/" && tokens[0].Line == 1 && tokens[0].Col == 1, "tok 0 COMMENT");
                Check(tokens[1].Type == TokenType.IDENT && tokens[1].Lexeme == "foo" && tokens[1].Line == 2 && tokens[1].Col == 1, "tok 1 IDENT");
                Check(tokens[2].Type == TokenType.DOT && tokens[2].Lexeme == "." && tokens[2].Line == 2 && tokens[2].Col == 4, "tok 2 DOT");
                Check(tokens[3].Type == TokenType.OUTPUT_REF && tokens[3].Lexeme == "o99" && tokens[3].Line == 2 && tokens[3].Col == 5, "tok 3 OUTPUT_REF");
                Check(tokens[4].Type == TokenType.STRING && tokens[4].Lexeme == "😀" && tokens[4].Line == 2 && tokens[4].Col == 9, "tok 4 STRING");
                Check(tokens[5].Type == TokenType.EOF && tokens[5].Lexeme == "" && tokens[5].Line == 2 && tokens[5].Col == 13, "tok 5 EOF");

                // Diagnostic table metadata lookups
                Check(DiagnosticTable.Stage("L001") == "lexer", "diag stage L001");
                Check(DiagnosticTable.Stage("P001") == "parser", "diag stage P001");
                Check(DiagnosticTable.Stage("S001") == "semantic", "diag stage S001");
                Check(DiagnosticTable.Stage("R001") == "runtime", "diag stage R001");
                Check(DiagnosticTable.Severity("L001") == DiagnosticSeverity.Error, "diag severity L001 error");
                Check(DiagnosticTable.Severity("S002") == DiagnosticSeverity.Warning, "diag severity S002 warning");
                Check(DiagnosticTable.DefaultMessage("L003") == "Unterminated comment", "diag default message L003");
                Check(DiagnosticTable.DefaultMessage("L004") == "Output surface reference out of range", "diag default message L004");
            }
            catch (Exception ex)
            {
                Check(false, "TestStructuredLexerDiagnostics: " + ex.Message);
            }
        }

        private static void TestStructuredParserDiagnostics()
        {
            var cases = new (string name, string source, string code, string message, int line, int column)[]
            {
                ("opening parenthesis", "search synth\nrender o0", "P001", "Expect '(' at line 2 col 8", 2, 8),
                ("closing parenthesis at EOF", "search synth\nrender(o0", "P002", "Expect ')' at line 2 col 10", 2, 10),
                ("identifier", "search synth\nlet = 1", "P001", "Expected identifier at line 2 col 5", 2, 5),
                ("assignment sign", "search synth\nlet x 1", "P001", "Expect '=' at line 2 col 7", 2, 7),
                ("block opening", "search synth\nif(true) return 1", "P001", "Expect '{' at line 2 col 10", 2, 10),
                ("end of input", "search synth\nrender(o0) xyz", "P001", "Expected end of input at line 2 col 12", 2, 12),
                ("call closing parenthesis", "search synth\nfoo(1", "P002", "Expect ')' at line 2 col 6", 2, 6),
                ("write3d separator", "search synth\nfoo().write3d(tex3d0 geo0)", "P001", "Expect ',' between tex3d and geo in write3d() at line 2 col 22", 2, 22),
                ("CRLF and tab", "// 😀\r\nsearch synth\r\n\trender(o0", "P002", "Expect ')' at line 3 col 11", 3, 11),
                ("UTF-16 column", "search synth\nlet x = \"😀\"; render o0", "P001", "Expect '(' at line 2 col 22", 2, 22),
            };

            foreach (var c in cases)
            {
                // Test via Parser.Parse(Lexer.Lex(source))
                try
                {
                    Parser.Parse(Lexer.Lex(c.source));
                    Check(false, "TestStructuredParserDiagnostics: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "parser diag message " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "parser diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == c.code, "parser diag code " + c.name + " (" + ex.Diagnostic.Code + " == " + c.code + ")");
                        Check(ex.Diagnostic.Stage == "parser", "parser diag stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "parser diag severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == c.line && ex.Diagnostic.Location.Column == c.column, "parser diag loc " + c.name);
                        Check(ex.Diagnostic.Span == null, "parser diag span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnostics: unexpected exception for " + c.name + ": " + ex);
                }

                // Test via DslCompiler.Compile(source)
                try
                {
                    DslCompiler.Compile(c.source, ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnostics compile: expected error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "compile parser diag message " + c.name);
                    Check(ex.Diagnostic != null && ex.Diagnostic.Code == c.code, "compile parser diag code " + c.name);
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnostics compile: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // Test explicit unavailable caller-token coordinates
            var unlocatedCases = new (object line, object col, string expectedMsg)[]
            {
                (null, null, "Expect '(' at line undefined col undefined"),
                (1, null, "Expect '(' at line 1 col undefined"),
                (0, 1, "Expect '(' at line 0 col 1"),
                (1, double.NaN, "Expect '(' at line 1 col NaN"),
            };

            foreach (var uc in unlocatedCases)
            {
                var tokens = Lexer.Lex("search synth\nrender o0");
                for (int i = 0; i < tokens.Count; i++)
                {
                    if (tokens[i].Type == TokenType.OUTPUT_REF)
                    {
                        tokens[i] = new Token(tokens[i].Type, tokens[i].Lexeme, uc.line, uc.col);
                    }
                }
                try
                {
                    Parser.Parse(tokens);
                    Check(false, "expected parse error for unlocated coordinates: " + uc.expectedMsg);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == uc.expectedMsg, "unlocated message: " + ex.Message + " == " + uc.expectedMsg);
                    Check(ex.Diagnostic != null, "unlocated diagnostic non-null");
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P001", "unlocated diag code P001");
                        Check(ex.Diagnostic.Location == null, "unlocated diag location null");
                        Check(ex.Diagnostic.Span == null, "unlocated diag span null");
                    }
                }
            }
        }

        private static void TestStructuredParserDiagnosticsP003Automation()
        {
            var cases = new (string name, string expr, string message)[]
            {
                ("osc unknown param", "osc(type: oscKind.sine, bogus: 1)", "osc() unknown parameter 'bogus' at line 2 col 1. Valid: type, min, max, speed, offset, seed"),
                ("midi keyword-only", "midi(1, 2, 3, 4, 5, 6)", "midi() name, id, cc, nrpn, zone and members are keyword-only at line 2 col 1"),
                ("midi unknown param", "midi(channel: 1, bogus: 2)", "midi() unknown parameter 'bogus' at line 2 col 1. Valid: channel, mode, min, max, sensitivity, name, id, cc, nrpn, zone, members"),
                ("midi excess positional", "midi(1, 2, 3, 4, 5, channel: 6)", "midi() has an excess positional argument at line 2 col 1"),
                ("midi requires channel or zone", "midi()", "midi() requires 'channel' or 'zone' argument at line 2 col 1"),
                ("midi channel and zone mutually exclusive", "midi(channel: 1, zone: 2)", "midi() 'channel' and 'zone' are mutually exclusive at line 2 col 1"),
                ("midi members requires zone", "midi(channel: 1, members: 2)", "midi() 'members' requires 'zone' at line 2 col 1"),
                ("midi id requires name", "midi(channel: 1, id: \"pad\")", "midi() 'id' requires readable 'name' at line 2 col 1"),
                ("midi name requires quoted string", "midi(channel: 1, name: 1)", "midi() 'name' requires a quoted string at line 2 col 1"),
                ("midi name must not be empty", "midi(channel: 1, name: \"\")", "midi() 'name' must not be empty at line 2 col 1"),
                ("midi id requires quoted string", "midi(channel: 1, name: \"pad\", id: 1)", "midi() 'id' requires a quoted string at line 2 col 1"),
                ("midi id must not be empty", "midi(channel: 1, name: \"pad\", id: \"\")", "midi() 'id' must not be empty at line 2 col 1"),
                ("audio keyword-only", "audio(1, 2, 3, 4)", "audio() channel, name and id are keyword-only at line 2 col 1"),
                ("audio unknown param", "audio(band: 1, bogus: 2)", "audio() unknown parameter 'bogus' at line 2 col 1. Valid: band, min, max, channel, name, id"),
                ("audio excess positional", "audio(1, 2, 3, band: 4)", "audio() has an excess positional argument at line 2 col 1"),
                ("audio requires band", "audio()", "audio() requires 'band' argument at line 2 col 1"),
                ("audio id requires name", "audio(band: 1, id: \"mic\")", "audio() 'id' requires readable 'name' at line 2 col 1"),
                ("audio selected device requires channel", "audio(band: 1, name: \"mic\")", "audio() selected device requires both 'name' and 'channel' at line 2 col 1"),
                ("audio name requires quoted string", "audio(band: 1, channel: 1, name: 1)", "audio() 'name' requires a quoted string at line 2 col 1"),
                ("audio name must not be empty", "audio(band: 1, channel: 1, name: \"\")", "audio() 'name' must not be empty at line 2 col 1"),
                ("audio id requires quoted string", "audio(band: 1, channel: 1, name: \"mic\", id: 1)", "audio() 'id' requires a quoted string at line 2 col 1"),
                ("audio id must not be empty", "audio(band: 1, channel: 1, name: \"mic\", id: \"\")", "audio() 'id' must not be empty at line 2 col 1"),
            };

            foreach (var c in cases)
            {
                try
                {
                    string src = "search synth\n" + c.expr;
                    Parser.Parse(Lexer.Lex(src), ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnosticsP003Automation: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "P003 msg " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "P003 diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P003", "P003 code " + c.name);
                        Check(ex.Diagnostic.Stage == "parser", "P003 stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "P003 severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == 2 && ex.Diagnostic.Location.Column == 1, "P003 loc " + c.name);
                        Check(ex.Diagnostic.Span == null, "P003 span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnosticsP003Automation: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // coordinates with CRLF, tab, and surrogate pairs
            try
            {
                string utfSrc = "search synth\r\n\tlet x = \"😀\"; let y = midi()";
                Parser.Parse(Lexer.Lex(utfSrc), ProbeRegistry());
                Check(false, "expected parse error for midi in utfSrc");
            }
            catch (DslSyntaxError ex)
            {
                Check(ex.Diagnostic != null && ex.Diagnostic.Code == "P003", "P003 utf code");
                Check(ex.Diagnostic != null && ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == 2 && ex.Diagnostic.Location.Column == 24, "P003 utf loc");
            }
        }

        private static void TestStructuredParserDiagnosticsP004Search()
        {
            string missingMsg = "Missing required 'search' directive. Every program must start with 'search <namespace>, ...' to specify namespace search order.";
            var cases = new (string name, string source, string message, int line, int column)[]
            {
                ("empty program", "", missingMsg, 1, 1),
                ("missing directive after statements", "let x = 1", missingMsg, 1, 10),
                ("duplicate search directive", "search synth\nsearch filter", "Only one search directive is allowed per program at line 2 col 1", 2, 1),
                ("misplaced search directive", "let x = 1\nsearch synth", "'search' directive must appear before other statements at line 2 col 1", 2, 1),
                ("nested search directive", "search synth\nif (true) {\n  search filter\n}", "'search' directive is only allowed at the start of the program at line 3 col 3", 3, 3),
                ("missing first namespace", "search", "Expected namespace identifier after search at line 1 col 7", 1, 7),
                ("missing trailing namespace", "search synth,", "Expected namespace identifier after comma at line 1 col 14", 1, 14),
                ("CRLF offset", "search synth\r\nsearch filter", "Only one search directive is allowed per program at line 2 col 1", 2, 1),
                ("UTF-16 column offset", "search synth\nlet x = \"😀\"; search filter", "'search' directive must appear before other statements at line 2 col 15", 2, 15),
            };

            foreach (var c in cases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(c.source), ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnosticsP004Search: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "P004 msg " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "P004 diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P004", "P004 code " + c.name);
                        Check(ex.Diagnostic.Stage == "parser", "P004 stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "P004 severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == c.line && ex.Diagnostic.Location.Column == c.column, "P004 loc " + c.name);
                        Check(ex.Diagnostic.Span == null, "P004 span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnosticsP004Search: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // Invalid namespace test
            try
            {
                Parser.Parse(Lexer.Lex("search nonexistentNamespace\nrender(o0)\n"), ProbeRegistry());
                Check(false, "TestStructuredParserDiagnosticsP004Search: expected invalid namespace error");
            }
            catch (DslSyntaxError ex)
            {
                Check(ex.Diagnostic != null && ex.Diagnostic.Code == "P004", "P004 invalid namespace code");
                Check(ex.Diagnostic != null && ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == 1 && ex.Diagnostic.Location.Column == 8, "P004 invalid namespace location");
                Check(ex.Message.StartsWith("Invalid namespace 'nonexistentNamespace' at line 1 col 8"), "P004 invalid namespace message start");
            }

            // Unavailable caller-token coordinates test for P003 and P004
            var unlocatedCases = new (object line, object col, string lineStr, string colStr)[]
            {
                (null, null, "undefined", "undefined"),
                (1, null, "1", "undefined"),
                (0, 1, "0", "1"),
                (1, double.NaN, "1", "NaN"),
            };

            foreach (var uc in unlocatedCases)
            {
                var tokens = new List<Token>
                {
                    new Token(TokenType.SEARCH, "search", 1, 1),
                    new Token(TokenType.IDENT, "synth", 1, 8),
                    new Token(TokenType.IDENT, "midi", uc.line, uc.col),
                    new Token(TokenType.LPAREN, "(", 2, 5),
                    new Token(TokenType.RPAREN, ")", 2, 6),
                    new Token(TokenType.EOF, "", 2, 7)
                };
                try
                {
                    Parser.Parse(tokens, ProbeRegistry());
                    Check(false, "expected parse error for unlocated midi coordinates");
                }
                catch (DslSyntaxError ex)
                {
                    string expectedMsg = $"midi() requires 'channel' or 'zone' argument at line {uc.lineStr} col {uc.colStr}";
                    Check(ex.Message == expectedMsg, "unlocated P003 message: " + ex.Message + " == " + expectedMsg);
                    Check(ex.Diagnostic != null, "unlocated P003 diagnostic non-null");
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P003", "unlocated diag code P003");
                        Check(ex.Diagnostic.Location == null, "unlocated diag location null");
                        Check(ex.Diagnostic.Span == null, "unlocated diag span null");
                    }
                }

                var eofTokens = new List<Token>
                {
                    new Token(TokenType.EOF, "", uc.line, uc.col)
                };
                try
                {
                    Parser.Parse(eofTokens, ProbeRegistry());
                    Check(false, "expected parse error for unlocated missing search");
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == missingMsg, "unlocated P004 missing search msg: " + ex.Message);
                    Check(ex.Diagnostic != null, "unlocated P004 diagnostic non-null");
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P004", "unlocated diag code P004");
                        Check(ex.Diagnostic.Location == null, "unlocated diag location null");
                        Check(ex.Diagnostic.Span == null, "unlocated diag span null");
                    }
                }
            }
        }

        private static void TestStructuredParserDiagnosticsP005Output()
        {
            var cases = new (string name, string source, string message, int line, int column)[]
            {
                ("render string target", "search synth\nrender(\"o0\")", "Expected output reference in render()", 2, 8),
                ("render numeric target", "search synth\nrender(1)", "Expected output reference in render()", 2, 8),
                ("render EOF target", "search synth\nrender(", "Expected output reference in render()", 2, 8),
                ("expression context write", "search synth\nlet x = diagProbe().write(o0)", "'.write()' is only allowed in statement context at line 2 col 21", 2, 21),
                ("expression context write3d", "search synth\nlet x = diagProbe().write3d(vol0, geo0)", "'.write()' is only allowed in statement context at line 2 col 21", 2, 21),
                ("render call write argument", "search synth\nrender(diagProbe().write(o0))", "Expected output reference in render()", 2, 8),
                ("write numeric surface", "search synth\ndiagProbe().write(1)", "write() requires an explicit surface reference (e.g., o0, o1, xyz0, vel0, rgba0, mesh0, none) at line 2 col 19", 2, 19),
                ("write empty surface", "search synth\ndiagProbe().write()", "write() requires an explicit surface reference (e.g., o0, o1, xyz0, vel0, rgba0, mesh0, none) at line 2 col 19", 2, 19),
                ("write unknown identifier", "search synth\ndiagProbe().write(bogus)", "write() requires an explicit surface reference (e.g., o0, o1, xyz0, vel0, rgba0, mesh0, none) at line 2 col 19", 2, 19),
                ("write at EOF", "search synth\ndiagProbe().write(", "write() requires an explicit surface reference (e.g., o0, o1, xyz0, vel0, rgba0, mesh0, none) at line 2 col 19", 2, 19),
                ("write3d numeric texture", "search synth\ndiagProbe().write3d(1, geo0)", "Expected tex3d reference in write3d() at line 2 col 21", 2, 21),
                ("write3d empty texture", "search synth\ndiagProbe().write3d()", "Expected tex3d reference in write3d() at line 2 col 21", 2, 21),
                ("write3d texture at EOF", "search synth\ndiagProbe().write3d(", "Expected tex3d reference in write3d() at line 2 col 21", 2, 21),
                ("write3d numeric geometry", "search synth\ndiagProbe().write3d(vol0, 1)", "Expected geo reference in write3d() at line 2 col 27", 2, 27),
                ("write3d geometry at EOF", "search synth\ndiagProbe().write3d(vol0,", "Expected geo reference in write3d() at line 2 col 26", 2, 26),
                ("CRLF and tab render target", "// 😀\r\nsearch synth\r\n\trender(\"😀\")", "Expected output reference in render()", 3, 9),
                ("UTF-16 render target column", "search synth\nlet x = \"😀\"; render(none)", "Expected output reference in render()", 2, 22),
            };

            foreach (var c in cases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(c.source), ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnosticsP005Output: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "P005 msg " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "P005 diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P005", "P005 code " + c.name + " (" + ex.Diagnostic.Code + " == P005)");
                        Check(ex.Diagnostic.Stage == "parser", "P005 stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "P005 severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == c.line && ex.Diagnostic.Location.Column == c.column, "P005 loc " + c.name + $" ({ex.Diagnostic.Location?.Line},{ex.Diagnostic.Location?.Column} == {c.line},{c.column})");
                        Check(ex.Diagnostic.Span == null, "P005 span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnosticsP005Output: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // Unavailable caller-token coordinates test for P005
            var unlocatedCases = new (object line, object col, string lineStr, string colStr)[]
            {
                (null, null, "undefined", "undefined"),
                (1, null, "1", "undefined"),
                (0, 1, "0", "1"),
                (1, double.NaN, "1", "NaN"),
            };

            var outputFailures = new (string name, string src)[]
            {
                ("render string target", "search synth\nrender(\"o0\")"),
                ("render numeric target", "search synth\nrender(1)"),
                ("expression context write", "search synth\nlet x = diagProbe().write(o0)"),
                ("expression context write3d", "search synth\nlet x = diagProbe().write3d(vol0, geo0)"),
                ("write numeric surface", "search synth\ndiagProbe().write(1)"),
                ("write at EOF", "search synth\ndiagProbe().write("),
                ("invalid write3d texture", "search synth\ndiagProbe().write3d(1, geo0)"),
                ("write3d texture at EOF", "search synth\ndiagProbe().write3d("),
                ("invalid write3d geometry", "search synth\ndiagProbe().write3d(vol0, 1)"),
                ("write3d geometry at EOF", "search synth\ndiagProbe().write3d(vol0,"),
                ("CRLF and tab render target", "// 😀\r\nsearch synth\r\n\trender(\"😀\")"),
                ("UTF-16 render target column", "search synth\nlet x = \"😀\"; render(none)"),
            };

            foreach (var of in outputFailures)
            {
                foreach (var uc in unlocatedCases)
                {
                    var tokens = new List<Token>();
                    foreach (var t in Lexer.Lex(of.src))
                    {
                        tokens.Add(new Token(t.Type, t.Lexeme, uc.line, uc.col));
                    }
                    try
                    {
                        Parser.Parse(tokens, ProbeRegistry());
                        Check(false, "expected parse error for unlocated " + of.name);
                    }
                    catch (DslSyntaxError ex)
                    {
                        Check(ex.Diagnostic != null, "unlocated P005 diag non-null " + of.name);
                        if (ex.Diagnostic != null)
                        {
                            Check(ex.Diagnostic.Code == "P005", "unlocated diag code P005 for " + of.name);
                            Check(ex.Diagnostic.Location == null, "unlocated diag location null for " + of.name);
                            Check(ex.Diagnostic.Span == null, "unlocated diag span null for " + of.name);
                        }
                    }
                }
            }

            // Valid output operations AST check
            string[] validSurfaces = { "o0", "xyz0", "vel0", "rgba0", "mesh0", "none" };
            foreach (var s in validSurfaces)
            {
                try
                {
                    var ast = Parser.Parse(Lexer.Lex($"search synth\ndiagProbe().write({s})"), ProbeRegistry());
                    Check(ast != null && ast.Plans.Count > 0, "valid write ast for " + s);
                }
                catch (Exception ex)
                {
                    Check(false, "valid write failed for " + s + ": " + ex.Message);
                }
            }

            var validWrite3d = new (string tex, string geo)[]
            {
                ("vol0", "geo0"),
                ("o0", "o1"),
                ("volume", "geometry"),
            };
            foreach (var w in validWrite3d)
            {
                try
                {
                    var ast = Parser.Parse(Lexer.Lex($"search synth\ndiagProbe().write3d({w.tex}, {w.geo})"), ProbeRegistry());
                    Check(ast != null && ast.Plans.Count > 0, $"valid write3d ast for {w.tex}, {w.geo}");
                }
                catch (Exception ex)
                {
                    Check(false, $"valid write3d failed for {w.tex}, {w.geo}: {ex.Message}");
                }
            }
        }

        private static void TestStructuredParserDiagnosticsP006Subchain()
        {
            var cases = new (string name, string source, string message, int line, int column)[]
            {
                ("non-string argument", "search synth\nread(o0).subchain(name: 1) { .diagProbe() }", "Expected string value for subchain name at line 2 col 25", 2, 25),
                ("argument at EOF", "search synth\nread(o0).subchain(name:", "Expected string value for subchain name at line 2 col 24", 2, 24),
                ("missing body dot", "search synth\nread(o0).subchain() { diagProbe() }", "Expected '.' before chain element in subchain body at line 2 col 23", 2, 23),
                ("body at EOF", "search synth\nread(o0).subchain() {", "Expected '.' before chain element in subchain body at line 2 col 22", 2, 22),
                ("empty body", "search synth\nread(o0).subchain() {}", "Subchain body cannot be empty at line 2 col 10", 2, 10),
                ("comment-only body", "search synth\nread(o0).subchain() { /* empty */ }", "Subchain body cannot be empty at line 2 col 10", 2, 10),
                ("CRLF tab and UTF-16 argument", "// 😀\r\nsearch synth\r\n\tread(o0).subchain(name: \"😀\", id: 1) { .diagProbe() }", "Expected string value for subchain id at line 3 col 36", 3, 36),
                ("missing dot after comment", "search synth\nread(o0).subchain() { /* 😀 */ missing() }", "Expected '.' before chain element in subchain body at line 2 col 32", 2, 32),
                ("unclosed nonempty body", "search synth\nread(o0).subchain() { .diagProbe()", "Expected '.' before chain element in subchain body at line 2 col 35", 2, 35),
            };

            foreach (var c in cases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(c.source), ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnosticsP006Subchain: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "P006 msg " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "P006 diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P006", "P006 code " + c.name + " (" + ex.Diagnostic.Code + " == P006)");
                        Check(ex.Diagnostic.Stage == "parser", "P006 stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "P006 severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == c.line && ex.Diagnostic.Location.Column == c.column, "P006 loc " + c.name + $" ({ex.Diagnostic.Location?.Line},{ex.Diagnostic.Location?.Column} == {c.line},{c.column})");
                        Check(ex.Diagnostic.Span == null, "P006 span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnosticsP006Subchain: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // Unavailable caller-token coordinates test for P006
            var unlocatedCases = new (object line, object col, string lineStr, string colStr)[]
            {
                (null, null, "undefined", "undefined"),
                (1, null, "1", "undefined"),
                (0, 1, "0", "1"),
                (1, double.NaN, "1", "NaN"),
            };

            foreach (var c in cases)
            {
                foreach (var uc in unlocatedCases)
                {
                    var tokens = new List<Token>();
                    foreach (var t in Lexer.Lex(c.source))
                    {
                        tokens.Add(new Token(t.Type, t.Lexeme, uc.line, uc.col));
                    }
                    try
                    {
                        Parser.Parse(tokens, ProbeRegistry());
                        Check(false, "expected parse error for unlocated " + c.name);
                    }
                    catch (DslSyntaxError ex)
                    {
                        Check(ex.Diagnostic != null, "unlocated P006 diag non-null " + c.name);
                        if (ex.Diagnostic != null)
                        {
                            Check(ex.Diagnostic.Code == "P006", "unlocated diag code P006 for " + c.name);
                            Check(ex.Diagnostic.Location == null, "unlocated diag location null for " + c.name);
                            Check(ex.Diagnostic.Span == null, "unlocated diag span null for " + c.name);
                        }
                    }
                }
            }

            // Shared expectation diagnostic precedence
            var precedenceCases = new (string source, string code, string message)[]
            {
                ("search synth\nread(o0).subchain(1) {}", "P002", "Expect ')' after subchain arguments at line 2 col 19"),
                ("search synth\nread(o0).subchain() { . }", "P001", "Expected identifier at line 2 col 25"),
            };

            foreach (var pc in precedenceCases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(pc.source), ProbeRegistry());
                    Check(false, "expected error for precedence " + pc.code);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == pc.message, "precedence msg " + pc.code + " (" + ex.Message + " == " + pc.message + ")");
                    Check(ex.Diagnostic != null && ex.Diagnostic.Code == pc.code, "precedence code " + pc.code);
                }
            }

            // Valid subchains AST and validator steps
            var validCases = new (string args, string name, string id, int diagCount)[]
            {
                ("", null, null, 0),
                ("\"positional\"", "positional", null, 0),
                ("name: \"named\", id: \"s\"", "named", "s", 0),
                ("foo: \"x\" name: \"a\" name: \"b\" id: \"s\"", "b", "s", 5),
            };

            var reg = ProbeRegistry();
            foreach (var vc in validCases)
            {
                string source = $"search synth\nread(o0).subchain({vc.args}) {{ .diagFilter() }}.write(o1)";
                var tokens = Lexer.Lex(source);
                var ast = Parser.Parse(tokens, reg);
                Check(ast != null && ast.Plans.Count > 0, "valid subchain ast not null for " + vc.args);
                var chainStmt = ast.Plans[0] as ChainStatementNode;
                Check(chainStmt != null && chainStmt.Chain.Count > 1, "valid subchain chain count for " + vc.args);
                var subNode = chainStmt?.Chain[1] as SubchainNode;
                Check(subNode != null, "subNode is SubchainNode for " + vc.args);
                if (subNode != null)
                {
                    Check(subNode.Name == vc.name, $"subchain name '{subNode.Name}' == '{vc.name}'");
                    Check(subNode.Id == vc.id, $"subchain id '{subNode.Id}' == '{vc.id}'");
                    Check(subNode.Body.Count == 1, "subchain body count == 1");
                    var call = subNode.Body[0] as CallNode;
                    Check(call != null && call.Name == "diagFilter", "subchain body call is diagFilter");
                    Check(subNode.LocLine == 2 && subNode.LocCol == 10, $"subchain loc ({subNode.LocLine},{subNode.LocCol}) == (2,10)");
                }

                var validated = Validator.Validate(ast, reg);
                Check(validated.Diagnostics.Count == vc.diagCount, "valid subchain diagnostics count for " + vc.args);
                Check(validated.Plans.Count == 1, "valid subchain 1 plan for " + vc.args);
                var steps = validated.Plans[0].Chain;
                Check(steps.Count == 5, "valid subchain 5 steps for " + vc.args);
                if (steps.Count == 5)
                {
                    Check(steps[0].Op == "_read" && steps[0].Builtin && steps[0].Temp == 0, "step 0 _read");
                    Check(steps[1].Op == "_subchain_begin" && steps[1].Builtin && steps[1].Temp == 1 && steps[1].From == 0, "step 1 _subchain_begin");
                    Check(steps[1].Args.Get("name")?.String == vc.name, $"step 1 name == {vc.name}");
                    Check(steps[1].Args.Get("id")?.String == vc.id, $"step 1 id == {vc.id}");
                    Check(steps[2].Op == "synth.diagFilter" && !steps[2].Builtin && steps[2].Temp == 2 && steps[2].From == 1, "step 2 synth.diagFilter");
                    Check(steps[3].Op == "_subchain_end" && steps[3].Builtin && steps[3].Temp == 3 && steps[3].From == 2, "step 3 _subchain_end");
                    Check(steps[3].Args.Get("name")?.String == vc.name, $"step 3 name == {vc.name}");
                    Check(steps[3].Args.Get("id")?.String == vc.id, $"step 3 id == {vc.id}");
                    Check(steps[4].Op == "_write" && steps[4].Builtin && steps[4].Temp == 4 && steps[4].From == 3, "step 4 _write");
                }
                Check(validated.Render == null, "valid subchain render null for " + vc.args);
            }
        }

        private static void TestSubchainArgumentDiagnosticsGAP027()
        {
            var reg = ProbeRegistry();

            // 1. P008: Unknown subchain key
            {
                string source = "search synth\nread(o0).subchain(nme: \"typo\", name: \"ok\") { .diagFilter() }.write(o1)";
                var ast = Parser.Parse(Lexer.Lex(source), reg);
                var sub = (ast.Plans[0] as ChainStatementNode)?.Chain[1] as SubchainNode;
                Check(sub != null && sub.Name == "ok" && sub.Id == null, "P008: discarded nme from AST");
                var validated = Validator.Validate(ast, reg);
                var p008 = validated.Diagnostics.FindAll(d => d.Code == "P008");
                Check(p008.Count == 1, "P008 count == 1");
                if (p008.Count == 1)
                {
                    Check(p008[0].Severity == DiagnosticSeverity.Warning, "P008 severity warning");
                    Check(p008[0].Message.Contains("Unknown subchain argument 'nme'"), "P008 message contains nme");
                    Check(p008[0].Location != null && p008[0].Location.Line == 2 && p008[0].Location.Column == 19, "P008 location (2,19)");
                }
            }

            // 2. P009: Duplicate subchain key
            {
                string source = "search synth\nread(o0).subchain(name: \"first\", name: \"second\") { .diagFilter() }.write(o1)";
                var ast = Parser.Parse(Lexer.Lex(source), reg);
                var sub = (ast.Plans[0] as ChainStatementNode)?.Chain[1] as SubchainNode;
                Check(sub != null && sub.Name == "second", "P009: last value second wins");
                var validated = Validator.Validate(ast, reg);
                var p009 = validated.Diagnostics.FindAll(d => d.Code == "P009");
                Check(p009.Count == 1, "P009 count == 1");
                if (p009.Count == 1)
                {
                    Check(p009[0].Severity == DiagnosticSeverity.Warning, "P009 severity warning");
                    Check(p009[0].Message.Contains("Duplicate subchain argument 'name'"), "P009 message contains name");
                    Check(p009[0].Location != null && p009[0].Location.Line == 2 && p009[0].Location.Column == 34, $"P009 location ({p009[0].Location?.Line},{p009[0].Location?.Column} == 2,34)");
                }
            }

            // 3. P010: Missing comma separator
            {
                string source = "search synth\nread(o0).subchain(name: \"a\" id: \"b\") { .diagFilter() }.write(o1)";
                var ast = Parser.Parse(Lexer.Lex(source), reg);
                var sub = (ast.Plans[0] as ChainStatementNode)?.Chain[1] as SubchainNode;
                Check(sub != null && sub.Name == "a" && sub.Id == "b", "P010: AST parsed both name and id");
                var validated = Validator.Validate(ast, reg);
                var p010 = validated.Diagnostics.FindAll(d => d.Code == "P010");
                Check(p010.Count == 1, "P010 count == 1");
                if (p010.Count == 1)
                {
                    Check(p010[0].Severity == DiagnosticSeverity.Warning, "P010 severity warning");
                    Check(p010[0].Message.Contains("Missing ',' between subchain arguments"), "P010 message text");
                    Check(p010[0].Location != null && p010[0].Location.Line == 2 && p010[0].Location.Column == 29, "P010 location (2,29)");
                }
            }

            // 4. Co-occurring violations in source order
            {
                string source = "search synth\nread(o0).subchain(nme: \"x\", name: \"a\" name: \"b\") { .diagFilter() }.write(o1)";
                var ast = Parser.Parse(Lexer.Lex(source), reg);
                var validated = Validator.Validate(ast, reg);
                Check(validated.Diagnostics.Count == 3, "co-occurring diagnostics count == 3");
                if (validated.Diagnostics.Count == 3)
                {
                    Check(validated.Diagnostics[0].Code == "P008", "diag[0] is P008");
                    Check(validated.Diagnostics[1].Code == "P010", "diag[1] is P010");
                    Check(validated.Diagnostics[2].Code == "P009", "diag[2] is P009");
                }
            }

            // 5. Strict mode throws DslSyntaxError with Error severity
            var strictCases = new (string source, string code)[]
            {
                ("search synth\nread(o0).subchain(nme: \"x\") { .diagFilter() }.write(o1)", "P008"),
                ("search synth\nread(o0).subchain(name: \"a\", name: \"b\") { .diagFilter() }.write(o1)", "P009"),
                ("search synth\nread(o0).subchain(name: \"a\" id: \"b\") { .diagFilter() }.write(o1)", "P010"),
            };
            var strictOpt = new ParserOptions { SubchainArguments = "strict" };
            foreach (var sc in strictCases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(sc.source), reg, strictOpt);
                    Check(false, "strict mode expected exception for " + sc.code);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Diagnostic != null && ex.Diagnostic.Code == sc.code, "strict mode code " + sc.code);
                    Check(ex.Diagnostic != null && ex.Diagnostic.Severity == DiagnosticSeverity.Error, "strict mode severity Error for " + sc.code);
                }
            }

            // 6. DslCompiler integration: options forwarding
            {
                string dsl = "search synth\nread(o0).subchain(nme: \"x\") { .diagFilter() }.write(o1)\nrender(o1)\n";
                // Default mode succeeds
                var graph = DslCompiler.Compile(dsl, reg);
                Check(graph != null, "DslCompiler default mode succeeds with P008 warning");

                // Strict mode throws
                try
                {
                    DslCompiler.Compile(dsl, reg, strictOpt);
                    Check(false, "DslCompiler strict mode expected error");
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Diagnostic != null && ex.Diagnostic.Code == "P008", "DslCompiler strict throws P008");
                }
            }

            // 7. Preserves unavailable caller-token coordinates without throwing
            {
                var unlocatedCases = new (object line, object col, string lineStr, string colStr)[]
                {
                    (null, null, "undefined", "undefined"),
                    (1, null, "1", "undefined"),
                    (0, 1, "0", "1"),
                    (1, double.NaN, "1", "NaN"),
                };
                string dsl = "search synth\nread(o0).subchain(nme: \"x\") { .diagFilter() }.write(o1)";
                foreach (var uc in unlocatedCases)
                {
                    var tokens = new List<Token>();
                    foreach (var t in Lexer.Lex(dsl))
                        tokens.Add(new Token(t.Type, t.Lexeme, uc.line, uc.col));

                    var ast = Parser.Parse(tokens, reg);
                    var validated = Validator.Validate(ast, reg);
                    var p008 = validated.Diagnostics.Find(d => d.Code == "P008");
                    Check(p008 != null, "P008 reported for unlocated token");
                    if (p008 != null)
                    {
                        Check(p008.Message.Contains($"line {uc.lineStr} col {uc.colStr}"), $"P008 message coordinates {uc.lineStr},{uc.colStr}");
                    }
                }
            }
        }

        private static void TestStructuredParserDiagnosticsP007CallForm()
        {
            var cases = new (string name, string source, string message, int line, int column)[]
            {
                ("from named arguments", "search synth\nlet x = from(a: 1, b: 2)", "'from' does not support named arguments at line 2 col 9", 2, 9),
                ("from mixed named arguments", "search synth\nlet x = from(synth, diagProbe(), a: 1)", "'from' does not support named arguments at line 2 col 9", 2, 9),
                ("from missing second argument", "search synth\nlet x = from(synth)", "'from' requires exactly two arguments (namespace, call) at line 2 col 9", 2, 9),
                ("from namespace not an identifier", "search synth\nlet x = from(1, diagProbe())", "'from' namespace argument must be an identifier at line 2 col 9", 2, 9),
                ("from second argument not a call", "search synth\nlet x = from(synth, 1)", "'from' second argument must be a call expression at line 2 col 9", 2, 9),
                ("inline namespace", "search synth\nnd.noise()", "Inline namespace syntax 'nd.noise()' is not allowed. Use 'search nd' at the start of the program instead, at line 2 col 1", 2, 1),
                ("CRLF tab and UTF-16", "// 😀\r\nsearch synth\r\n\tnd.noise()", "Inline namespace syntax 'nd.noise()' is not allowed. Use 'search nd' at the start of the program instead, at line 3 col 2", 3, 2),
                ("UTF-16 inline namespace column", "search synth\nlet x = \"😀\"; nd.noise()", "Inline namespace syntax 'nd.noise()' is not allowed. Use 'search nd' at the start of the program instead, at line 2 col 15", 2, 15),
            };

            foreach (var c in cases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(c.source), ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnosticsP007CallForm: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "P007 msg " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "P007 diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P007", "P007 code " + c.name + " (" + ex.Diagnostic.Code + " == P007)");
                        Check(ex.Diagnostic.Stage == "parser", "P007 stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "P007 severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == c.line && ex.Diagnostic.Location.Column == c.column, "P007 loc " + c.name + $" ({ex.Diagnostic.Location?.Line},{ex.Diagnostic.Location?.Column} == {c.line},{c.column})");
                        Check(ex.Diagnostic.Span == null, "P007 span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnosticsP007CallForm: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // Unavailable caller-token coordinates test for P007
            var unlocatedCases = new (object line, object col)[]
            {
                (null, null),
                (1, null),
                (0, 1),
                (1, double.NaN),
            };

            foreach (var c in cases)
            {
                foreach (var uc in unlocatedCases)
                {
                    var tokens = new List<Token>();
                    foreach (var t in Lexer.Lex(c.source))
                    {
                        tokens.Add(new Token(t.Type, t.Lexeme, uc.line, uc.col));
                    }
                    try
                    {
                        Parser.Parse(tokens, ProbeRegistry());
                        Check(false, "expected parse error for unlocated P007 " + c.name);
                    }
                    catch (DslSyntaxError ex)
                    {
                        Check(ex.Diagnostic != null, "unlocated P007 diag non-null " + c.name);
                        if (ex.Diagnostic != null)
                        {
                            Check(ex.Diagnostic.Code == "P007", "unlocated diag code P007 for " + c.name);
                            Check(ex.Diagnostic.Location == null, "unlocated diag location null for " + c.name);
                            Check(ex.Diagnostic.Span == null, "unlocated diag span null for " + c.name);
                        }
                    }
                }
            }
        }

        private static void TestStructuredParserDiagnosticsP001RemainingExpectations()
        {
            var cases = new (string name, string source, string message, int line, int column)[]
            {
                ("expected expression in assignment", "search synth\nlet x = ;", "Expected expression after '=' at line 2 col 9", 2, 9),
                ("expected expression in keyword argument", "search synth\ndiagProbe(a: )", "Expected expression after '=' at line 2 col 14", 2, 14),
                ("expected closing bracket", "search synth\nlet x = [1 2]", "Expected ']' at line 2 col 12", 2, 12),
                ("expected identifier after dot", "search synth\nlet x = foo.+", "Expected identifier after '.' at line 2 col 13", 2, 13),
                ("unexpected primary token", "search synth\ndiagProbe(; 1)", "Unexpected token SEMICOLON at line 2 col 11", 2, 11),
                ("UTF-16 column", "search synth\nlet x = \"😀\"; let y = [1 2]", "Expected ']' at line 2 col 26", 2, 26),
            };

            foreach (var c in cases)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(c.source), ProbeRegistry());
                    Check(false, "TestStructuredParserDiagnosticsP001RemainingExpectations: expected parse error for " + c.name);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == c.message, "P001 msg " + c.name + " (" + ex.Message + " == " + c.message + ")");
                    Check(ex.Diagnostic != null, "P001 diag non-null " + c.name);
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P001", "diag code " + c.name + " (" + ex.Diagnostic.Code + " == P001)");
                        Check(ex.Diagnostic.Stage == "parser", "diag stage " + c.name);
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "diag severity " + c.name);
                        Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == c.line && ex.Diagnostic.Location.Column == c.column, "diag loc " + c.name + $" ({ex.Diagnostic.Location?.Line},{ex.Diagnostic.Location?.Column} == {c.line},{c.column})");
                        Check(ex.Diagnostic.Span == null, "diag span null " + c.name);
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "TestStructuredParserDiagnosticsP001RemainingExpectations: unexpected exception for " + c.name + ": " + ex);
                }
            }

            // Unavailable caller-token coordinates test for P001 cases
            var unlocatedCases = new (object line, object col)[]
            {
                (null, null),
                (1, null),
                (0, 1),
                (1, double.NaN),
            };

            foreach (var c in cases)
            {
                foreach (var uc in unlocatedCases)
                {
                    var tokens = new List<Token>();
                    foreach (var t in Lexer.Lex(c.source))
                    {
                        tokens.Add(new Token(t.Type, t.Lexeme, uc.line, uc.col));
                    }
                    try
                    {
                        Parser.Parse(tokens, ProbeRegistry());
                        Check(false, "expected parse error for unlocated " + c.name);
                    }
                    catch (DslSyntaxError ex)
                    {
                        Check(ex.Diagnostic != null, "unlocated diag non-null " + c.name);
                        if (ex.Diagnostic != null)
                        {
                            Check(ex.Diagnostic.Code == "P001", "unlocated diag code for " + c.name);
                            Check(ex.Diagnostic.Location == null, "unlocated diag location null for " + c.name);
                            Check(ex.Diagnostic.Span == null, "unlocated diag span null for " + c.name);
                        }
                    }
                }
            }
        }

        private static void TestNumberCoercionDiagnostics()
        {
            var unlocatedSources = new string[]
            {
                "search synth\nlet x = 1 + o0",
                "search synth\nlet x = diagProbe() + 1"
            };

            foreach (var src in unlocatedSources)
            {
                try
                {
                    Parser.Parse(Lexer.Lex(src), ProbeRegistry());
                    Check(false, "expected number coercion error for unlocated: " + src);
                }
                catch (DslSyntaxError ex)
                {
                    Check(ex.Message == "Expected number", "number coercion msg (" + ex.Message + " == Expected number)");
                    Check(ex.Diagnostic != null, "number coercion diag non-null");
                    if (ex.Diagnostic != null)
                    {
                        Check(ex.Diagnostic.Code == "P001", "number coercion diag code P001");
                        Check(ex.Diagnostic.Stage == "parser", "number coercion diag stage parser");
                        Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "number coercion diag severity error");
                        Check(ex.Diagnostic.Location == null, "number coercion diag location null");
                        Check(ex.Diagnostic.Span == null, "number coercion diag span null");
                    }
                }
            }

            string locatedSource = "search synth\nlet x = 1 + [1, 2]";
            try
            {
                Parser.Parse(Lexer.Lex(locatedSource), ProbeRegistry());
                Check(false, "expected number coercion error for located: " + locatedSource);
            }
            catch (DslSyntaxError ex)
            {
                Check(ex.Message == "Expected number", "located number coercion msg");
                Check(ex.Diagnostic != null, "located number coercion diag non-null");
                if (ex.Diagnostic != null)
                {
                    Check(ex.Diagnostic.Code == "P001", "located number coercion code P001");
                    Check(ex.Diagnostic.Stage == "parser", "located number coercion stage parser");
                    Check(ex.Diagnostic.Severity == DiagnosticSeverity.Error, "located number coercion severity error");
                    Check(ex.Diagnostic.Location != null && ex.Diagnostic.Location.Line == 2 && ex.Diagnostic.Location.Column == 13,
                        $"located number coercion loc ({ex.Diagnostic.Location?.Line},{ex.Diagnostic.Location?.Column} == 2,13)");
                    Check(ex.Diagnostic.Span == null, "located number coercion span null");
                }
            }
        }

        private static void TestValidCallForms()
        {
            var ast = Parser.Parse(Lexer.Lex("search synth\nlet x = from(synth, diagProbe())"), ProbeRegistry());
            Check(ast != null && ast.Vars.Count == 1, "valid from ast non-null");
            var call = ast.Vars[0].Expr as CallNode;
            Check(call != null, "valid from expr is CallNode");
            if (call != null)
            {
                Check(call.Name == "diagProbe", "valid from call name diagProbe");
                Check(call.Namespace != null, "valid from namespace non-null");
                if (call.Namespace != null)
                {
                    Check(call.Namespace.Name == "synth", "valid from namespace name synth");
                    Check(call.Namespace.FromOverride, "valid from fromOverride is true");
                }
            }

            var mixedAst = Parser.Parse(Lexer.Lex("search synth\nlet a = midi(1, channel: 2)"), ProbeRegistry());
            Check(mixedAst != null && mixedAst.Vars.Count == 1, "valid mixed midi ast non-null");
            var midi = mixedAst.Vars[0].Expr as MidiNode;
            Check(midi != null, "valid mixed midi is MidiNode");
            if (midi != null)
            {
                var chanNum = midi.Channel as NumberNode;
                Check(chanNum != null && chanNum.Value == 2.0, "valid mixed midi channel is 2");
            }
        }

        private static void TestRenderLandscape3dFilteringDefines()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);
                var effect = reg.GetOp("render.renderLandscape3d");
                Check(effect != null, "render.renderLandscape3d op registered");
                if (effect != null && effect.Effect != null)
                {
                    var globals = effect.Effect.Globals;
                    Check(globals != null && globals.Has("filtering"), "renderLandscape3d has filtering global");
                    var filtering = globals.Get("filtering");
                    Check(filtering.Get("define").AsString == "FILTERING", "filtering define is FILTERING");
                    Check(filtering.Get("default").AsNumber == 1.0, "filtering default is 1");
                    var choices = filtering.Get("choices");
                    Check(choices != null && choices.Get("isosurface").AsNumber == 0.0, "filtering isosurface is 0");
                    Check(choices != null && choices.Get("voxel").AsNumber == 1.0, "filtering voxel is 1");
                }

                // Default filtering (1 -> voxel)
                string dslDefault = "search synth3d, render\nshape3d().renderLandscape3d().write(o0)\nrender(o0)\n";
                var graphDefault = DslCompiler.Compile(dslDefault, reg);
                var passDefault = graphDefault.Passes.Find(p => p.EffectKey == "render.renderLandscape3d");
                Check(passDefault != null, "passDefault exists");
                Check(passDefault != null && passDefault.Defines["FILTERING"] == 1, "default filtering define is 1");

                // Explicit isosurface (0)
                string dslIso = "search synth3d, render\nshape3d().renderLandscape3d(filtering: isosurface).write(o0)\nrender(o0)\n";
                var graphIso = DslCompiler.Compile(dslIso, reg);
                var passIso = graphIso.Passes.Find(p => p.EffectKey == "render.renderLandscape3d");
                Check(passIso != null, "passIso exists");
                Check(passIso != null && passIso.Defines["FILTERING"] == 0, "isosurface filtering define is 0");

                // Explicit voxel (1)
                string dslVoxel = "search synth3d, render\nshape3d().renderLandscape3d(filtering: voxel).write(o0)\nrender(o0)\n";
                var graphVoxel = DslCompiler.Compile(dslVoxel, reg);
                var passVoxel = graphVoxel.Passes.Find(p => p.EffectKey == "render.renderLandscape3d");
                Check(passVoxel != null, "passVoxel exists");
                Check(passVoxel != null && passVoxel.Defines["FILTERING"] == 1, "voxel filtering define is 1");
            }
            catch (Exception ex)
            {
                Check(false, "TestRenderLandscape3dFilteringDefines: " + ex.Message);
            }
        }

        // GAP-004 (noisemaker declared range 4891b9953f9f..2f47612c2904; the
        // unported shader delta synced here is 9d3474df..2f47612c2904, with the
        // policies introduced by a021a283): definition-level mipmaps /
        // persistent / 3D-filter texture policies. The C# compiler carries them as
        // data only (the executor keeps its engine-wide NEAREST / single-mip /
        // no-preserve defaults); placement follows compiler.js extractTextureSpecs().
        private static void TestGap004TexturePolicyContract()
        {
            var reg = new EffectRegistry();
            // 2D texture declaring mipmaps + persistent; 3D texture declaring filter.
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Mip Probe\",\"namespace\":\"synth\",\"func\":\"mipProbe\",\"starter\":false," +
                "\"globals\":{},\"passes\":[{\"name\":\"render\",\"program\":\"automationProbe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}]," +
                "\"textures\":{\"_feedback\":{\"width\":\"input\",\"height\":\"input\"," +
                "\"format\":\"rgba16f\",\"mipmaps\":true,\"persistent\":true}}}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Filter 3D Probe\",\"namespace\":\"synth3d\",\"func\":\"filter3dProbe\"," +
                "\"starter\":false,\"globals\":{},\"passes\":[{\"name\":\"render\"," +
                "\"program\":\"automationProbe\",\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}]," +
                "\"textures3d\":{\"_vol\":{\"width\":\"input\",\"height\":\"input\",\"depth\":\"input\"," +
                "\"format\":\"rgba16f\",\"filter\":\"linear\"}}}"));
            // Edge case mirroring compiler.js extractTextureSpecs: a 2D-map entry
            // that authors is3D:true is treated as 3D by extractTextureSpecs (which
            // keys on effectSpec.is3D) — filter carries, mipmaps/persistent do not.
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Edge 3D Probe\",\"namespace\":\"synth\",\"func\":\"edge3dProbe\"," +
                "\"starter\":false,\"globals\":{},\"passes\":[{\"name\":\"render\"," +
                "\"program\":\"automationProbe\",\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}]," +
                "\"textures\":{\"_edge\":{\"width\":\"input\",\"height\":\"input\",\"depth\":\"input\"," +
                "\"is3D\":true,\"format\":\"rgba16f\",\"filter\":\"nearest\"}}}"));

            // 2D: mipmaps/persistent propagate from the definition into the graph model.
            RenderGraph g2d = DslCompiler.Compile(
                "search synth\nmipProbe().write(o0)\nrender(o0)\n", reg);
            string texId2d = null;
            foreach (var kv in g2d.Textures)
                if (kv.Key.Contains("_feedback")) { texId2d = kv.Key; break; }
            Check(texId2d != null, "GAP-004 2D texture spec present in graph");
            if (texId2d != null)
            {
                TextureSpec spec = g2d.Textures[texId2d];
                Check(spec.Mipmaps == true, "GAP-004 2D mipmaps propagated");
                Check(spec.Persistent == true, "GAP-004 2D persistent propagated");
                Check(spec.Filter == null, "GAP-004 2D spec carries no filter");
            }
            string json2d = DslCompiler.ToNormalizedJson(g2d);
            Check(json2d.Contains("\"mipmaps\":true,\"persistent\":true"),
                "GAP-004 normalized graph emits mipmaps+persistent in key order");

            // 3D: filter propagates from textures3d into the graph model.
            RenderGraph g3d = DslCompiler.Compile(
                "search synth3d\nfilter3dProbe().write(o0)\nrender(o0)\n", reg);
            string texId3d = null;
            foreach (var kv in g3d.Textures)
                if (kv.Key.Contains("_vol")) { texId3d = kv.Key; break; }
            Check(texId3d != null, "GAP-004 3D texture spec present in graph");
            if (texId3d != null)
            {
                TextureSpec spec3d = g3d.Textures[texId3d];
                Check(spec3d.Is3D, "GAP-004 3D spec is3D");
                Check(spec3d.Filter == "linear", "GAP-004 3D filter carried");
                Check(!spec3d.Mipmaps.HasValue && !spec3d.Persistent.HasValue,
                    "GAP-004 3D spec carries no mipmaps/persistent");
            }
            string json3d = DslCompiler.ToNormalizedJson(g3d);
            Check(json3d.Contains("\"is3D\":true,\"filter\":\"linear\""),
                "GAP-004 normalized graph emits filter after is3D in key order");

            // Edge: 2D-map entry authoring is3D:true + filter behaves like the 3D
            // branch (extractTextureSpecs keys on effectSpec.is3D).
            RenderGraph gEdge = DslCompiler.Compile(
                "search synth\nedge3dProbe().write(o0)\nrender(o0)\n", reg);
            string texIdEdge = null;
            foreach (var kv in gEdge.Textures)
                if (kv.Key.Contains("_edge")) { texIdEdge = kv.Key; break; }
            Check(texIdEdge != null, "GAP-004 edge texture spec present in graph");
            if (texIdEdge != null)
            {
                TextureSpec specEdge = gEdge.Textures[texIdEdge];
                Check(specEdge.Is3D, "GAP-004 edge spec is3D from authored flag");
                Check(specEdge.Filter == "nearest", "GAP-004 edge spec carries filter");
                Check(!specEdge.Mipmaps.HasValue && !specEdge.Persistent.HasValue,
                    "GAP-004 edge spec carries no mipmaps/persistent");
            }

            // GraphLoader round-trip: graph JSON declares the fields; loader parses them.
            string loaderJson = "{\"passes\":[],\"textures\":{" +
                "\"_mip\":{\"width\":128,\"height\":128,\"format\":\"rgba16f\"," +
                "\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]," +
                "\"mipmaps\":true,\"persistent\":false}," +
                "\"_vol\":{\"width\":\"screen\",\"height\":\"screen\",\"format\":\"rgba16f\"," +
                "\"usage\":[\"storage\",\"sample\",\"copySrc\",\"copyDst\"],\"depth\":64," +
                "\"is3D\":true,\"filter\":\"nearest\"}}}";
            RenderGraph loaded = RenderGraph.FromJson(loaderJson);
            TextureSpec mip = loaded.Textures["_mip"];
            Check(mip.Mipmaps == true, "GAP-004 loader parses 2D mipmaps");
            Check(mip.Persistent == false, "GAP-004 loader parses explicit 2D persistent:false");
            TextureSpec vol = loaded.Textures["_vol"];
            Check(vol.Filter == "nearest", "GAP-004 loader parses 3D filter");
            Check(vol.Is3D, "GAP-004 loader parses 3D is3D");

            // Negative placement: filter is 3D-only in the loader too — a
            // hand-authored 2D spec with "filter" must not be parsed.
            string negJson = "{\"passes\":[],\"textures\":{" +
                "\"_bad\":{\"width\":64,\"height\":64,\"format\":\"rgba16f\"," +
                "\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]," +
                "\"filter\":\"linear\"}}}";
            TextureSpec bad = RenderGraph.FromJson(negJson).Textures["_bad"];
            Check(bad.Filter == null, "GAP-004 loader rejects 2D filter placement");
            string neg3dJson = "{\"passes\":[],\"textures\":{" +
                "\"_bad3d\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"," +
                "\"usage\":[\"storage\",\"sample\",\"copySrc\",\"copyDst\"],\"depth\":16," +
                "\"is3D\":true,\"mipmaps\":true}}}";
            TextureSpec bad3d = RenderGraph.FromJson(neg3dJson).Textures["_bad3d"];
            Check(!bad3d.Mipmaps.HasValue, "GAP-004 loader rejects 3D mipmaps placement");
            // Whitelist: only "nearest"/"linear" pass the loader (validator parity).
            string negValJson = "{\"passes\":[],\"textures\":{" +
                "\"_badval\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"," +
                "\"usage\":[\"storage\",\"sample\",\"copySrc\",\"copyDst\"],\"depth\":16," +
                "\"is3D\":true,\"filter\":\"trilinear\"}}}";
            TextureSpec badval = RenderGraph.FromJson(negValJson).Textures["_badval"];
            Check(badval.Filter == null, "GAP-004 loader whitelist rejects unknown filter");
        }

        // GAP-005 pass-field row (noisemaker@fa83eeab): expand() copies name/type/
        // clear/viewport/samplerTypes verbatim onto every expanded pass. Mirrors
        // shaders/tests/test_pass_fields.js at the C# model level: verbatim copy,
        // the x/y + w??width/h??height viewport grammar, authored `clear: null`
        // round-trips as null, and unauthored parity (fields stay null/false and
        // the normalized graph gains no clear key).
        private static void TestGap005PassFieldsContract()
        {
            var reg = new EffectRegistry();
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Pass Field Probe\",\"namespace\":\"synth\",\"func\":\"passFieldProbe\"," +
                "\"starter\":true,\"globals\":{},\"passes\":[{" +
                "\"name\":\"label\",\"program\":\"automationProbe\",\"type\":\"compute\"," +
                "\"clear\":false,\"samplerTypes\":{\"source\":\"nearest\"}," +
                "\"viewport\":{\"x\":16,\"y\":32,\"w\":64,\"height\":128}," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}]," +
                "\"textures\":{}}"));
            RenderGraph g = DslCompiler.Compile(
                "search synth\npassFieldProbe().write(o0)\nrender(o0)\n", reg);
            Pass p = g.Passes[0];
            Check(p.PassName == "label", "GAP-005 name copied verbatim");
            Check(p.DeclaredType == "compute", "GAP-005 type copied verbatim");
            Check(p.ClearSpecified && p.Clear != null && p.Clear.Kind == JsonKind.Bool && !p.Clear.AsBool,
                "GAP-005 clear copied verbatim (authored false)");
            Check(p.SamplerTypes != null && p.SamplerTypes.Get("source").AsString == "nearest",
                "GAP-005 samplerTypes copied verbatim");
            // Viewport grammar: numeric x/y pass through as Number Dims; w wins over
            // the width/height aliases (upstream reads spec.w ?? spec.width).
            Check(p.ViewportX != null && p.ViewportX.Kind == DimKind.Number && p.ViewportX.Number == 16,
                "GAP-005 viewport x numeric passthrough");
            Check(p.ViewportY != null && p.ViewportY.Kind == DimKind.Number && p.ViewportY.Number == 32,
                "GAP-005 viewport y numeric passthrough");
            Check(p.ViewportWidth != null && p.ViewportWidth.Kind == DimKind.Number && p.ViewportWidth.Number == 64,
                "GAP-005 viewport w beats width/height aliases");
            Check(p.ViewportHeight != null && p.ViewportHeight.Kind == DimKind.Number && p.ViewportHeight.Number == 128,
                "GAP-005 viewport height alias resolves");
            // Normalized graph: export-graph normalizePass carries clear and viewport
            // (when present) but not name/type/samplerTypes — the C# writer must match.
            string json = DslCompiler.ToNormalizedJson(g);
            Check(json.Contains("\"clear\":false"), "GAP-005 normalized graph emits authored clear");
            Check(json.IndexOf("\"clear\":false") < json.IndexOf("\"effectKey\""),
                "GAP-005 clear emitted before the metadata block (oracle key order)");
            Check(json.Contains("\"viewport\":{\"x\":16,\"y\":32,\"width\":64,\"height\":128}"),
                "GAP-057 normalized graph emits authored viewport in canonical x/y/width/height order");
            Check(json.IndexOf("\"viewport\":") > json.IndexOf("\"clear\":false") &&
                  json.IndexOf("\"viewport\":") < json.IndexOf("\"effectKey\""),
                "GAP-057 viewport emitted after clear/conditions and before effectKey");
            Check(!json.Contains("\"samplerTypes\"") &&
                  !json.Contains("\"declaredType\"") && !json.Contains("\"passName\""),
                "GAP-005 normalized graph stays schema-stable for labels/samplerTypes");

            // Authored `clear: null` round-trips as a present-but-null key.
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Clear Null Probe\",\"namespace\":\"synth\",\"func\":\"clearNullProbe\"," +
                "\"starter\":false,\"globals\":{},\"passes\":[{" +
                "\"program\":\"automationProbe\",\"clear\":null," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            RenderGraph gNull = DslCompiler.Compile(
                "search synth\nclearNullProbe().write(o0)\nrender(o0)\n", reg);
            Check(gNull.Passes[0].ClearSpecified && gNull.Passes[0].Clear == null,
                "GAP-005 authored clear:null keeps structural presence with null value");
            Check(DslCompiler.ToNormalizedJson(gNull).Contains("\"clear\":null"),
                "GAP-005 normalized graph emits authored clear:null");

            // Clear grammar: the reference consumes clear truthily only
            // (webgpu.js loadOp) — any JSON literal round-trips verbatim, matching
            // NMRenderBackend's bool/number/array ClearColorOf grammar.
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Clear Array Probe\",\"namespace\":\"synth\",\"func\":\"clearArrayProbe\"," +
                "\"starter\":false,\"globals\":{},\"passes\":[{" +
                "\"program\":\"automationProbe\",\"clear\":[1,0.5,0,1]," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            RenderGraph gArr = DslCompiler.Compile(
                "search synth\nclearArrayProbe().write(o0)\nrender(o0)\n", reg);
            JsonValue arrClear = gArr.Passes[0].Clear;
            Check(gArr.Passes[0].ClearSpecified && arrClear != null && arrClear.Kind == JsonKind.Array
                  && arrClear.AsArray.Count == 4 && arrClear.AsArray[1].AsNumber == 0.5,
                "GAP-005 clear array form round-trips verbatim");
            Check(DslCompiler.ToNormalizedJson(gArr).Contains("\"clear\":[1,0.5,0,1]"),
                "GAP-005 normalized graph emits authored clear array verbatim");

            // Clear truthiness (runtime consumption): the reference gates the clear
            // on `pass.clear ? 'clear' : 'load'` — exact JS truthiness. Absent,
            // JSON null, false, 0, and "" mean NO clear; any array (even empty),
            // object, non-zero number, or non-empty string means clear.
            Check(!GraphLoader.IsTruthy(null) && !GraphLoader.IsTruthy(JsonValue.Null)
                  && !GraphLoader.IsTruthy(JsonValue.Of(false))
                  && !GraphLoader.IsTruthy(JsonValue.Of(0.0))
                  && !GraphLoader.IsTruthy(JsonValue.Of("")),
                "GAP-005 clear falsy forms: null/false/0/empty-string do not clear");
            Check(GraphLoader.IsTruthy(JsonValue.Of(true))
                  && GraphLoader.IsTruthy(JsonValue.Of(1.0))
                  && GraphLoader.IsTruthy(JsonValue.Of("x"))
                  && GraphLoader.IsTruthy(JsonValue.Parse("[]"))
                  && GraphLoader.IsTruthy(JsonValue.Parse("[0]")),
                "GAP-005 clear truthy forms: true/1/non-empty string/any array clear");

            // Writer key order with repeat + clear + conditions: exercises the
            // reordered emission point byte-exactly (repeat -> clear -> conditions,
            // the oracle normalizePass order).
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Order Probe\",\"namespace\":\"synth\",\"func\":\"orderProbe\"," +
                "\"starter\":false,\"globals\":{},\"passes\":[{" +
                "\"program\":\"automationProbe\",\"repeat\":2,\"clear\":true," +
                "\"conditions\":{\"skipIf\":[{\"uniform\":\"amount\",\"equals\":0}]}," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            string orderJson = DslCompiler.ToNormalizedJson(DslCompiler.Compile(
                "search synth\norderProbe().write(o0)\nrender(o0)\n", reg));
            Check(orderJson.IndexOf("\"repeat\":2") < orderJson.IndexOf("\"clear\":true")
                  && orderJson.IndexOf("\"clear\":true") < orderJson.IndexOf("\"conditions\""),
                "GAP-005 writer emits repeat -> clear -> conditions in oracle order");

            // Unauthored parity: no pass-field keys, no clear emission.
            RenderGraph gNone = DslCompiler.Compile(
                "search synth\nautomationProbe(amount: 2).write(o0)\nrender(o0)\n", ProbeRegistry());
            Pass none = gNone.Passes[0];
            // The probe passDef authors name:"render" — copied verbatim; everything
            // else in the GAP-005 row stays unauthored (null/false).
            Check(none.PassName == "render" && none.DeclaredType == null && !none.ClearSpecified &&
                  none.Clear == null && none.SamplerTypes == null &&
                  none.ViewportX == null && none.ViewportY == null &&
                  none.ViewportWidth == null && none.ViewportHeight == null,
                "GAP-005 unauthored fields stay null/false");
            Check(!DslCompiler.ToNormalizedJson(gNone).Contains("\"clear\""),
                "GAP-005 unauthored pass emits no clear key");

            // GraphLoader round-trip: hand-authored graph JSON carries the fields;
            // the w-alias wins over width (same precedence as the live path).
            string loaderJson = "{\"passes\":[{" +
                "\"id\":\"n0_pass_0\",\"passType\":\"effect\",\"namespace\":null,\"func\":null," +
                "\"progName\":\"probe\",\"program\":\"probe\",\"defines\":{},\"inputs\":{}," +
                "\"outputs\":{},\"uniforms\":{},\"uniformSpecs\":{}," +
                "\"name\":\"label\",\"type\":\"compute\",\"clear\":false," +
                "\"samplerTypes\":{\"source\":\"repeat\"}," +
                "\"viewport\":{\"y\":8,\"width\":256,\"h\":16}}],\"textures\":{}}";
            Pass loaded = RenderGraph.FromJson(loaderJson).Passes[0];
            Check(loaded.PassName == "label" && loaded.DeclaredType == "compute",
                "GAP-005 loader parses name/type");
            Check(loaded.ClearSpecified && loaded.Clear != null && !loaded.Clear.AsBool,
                "GAP-005 loader parses clear presence + value");
            Check(loaded.SamplerTypes != null && loaded.SamplerTypes.Get("source").AsString == "repeat",
                "GAP-005 loader parses samplerTypes");
            Check(loaded.ViewportY != null && loaded.ViewportY.Number == 8,
                "GAP-005 loader parses viewport y");
            Check(loaded.ViewportWidth != null && loaded.ViewportWidth.Number == 256,
                "GAP-005 loader parses viewport width");
            Check(loaded.ViewportHeight != null && loaded.ViewportHeight.Number == 16,
                "GAP-005 loader parses viewport h alias");
            Check(loaded.ViewportX == null, "GAP-005 loader leaves viewport x at default");
        }

        // GAP-006 runtime texture-pooling safety (noisemaker@6113da00 + 95743621):
        // TexturePoolability.ComputePoolable refuses unsafe phys-slot sharing with
        // the exact reference refusal rules — persistent/mipmaps/3D policy,
        // first-touch-read, self-sample, scatter (drawMode) / blend writes, and a
        // viewport write without a truthy clear — while identical plain 2D specs
        // with write-first lifetimes stay poolable. Mirrors the refusal branches of
        // shaders/tests/test_resource_pooling.js at the C# graph level.
        private static void TestGap006TexturePoolability()
        {
            // Shared-safe: two identical plain 2D virtuals, both write-first, disjoint
            // lifetimes (a produced at pass 0, read at pass 1; b produced at pass 1).
            RenderGraph safe = PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{\"source\":\"_a\"},\"outputs\":{\"fragColor\":\"_b\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                "{\"_a\":\"phys_0\",\"_b\":\"phys_0\"}");
            var safeSet = TexturePoolability.ComputePoolable(safe);
            Check(safeSet.Contains("_a") && safeSet.Contains("_b"),
                "GAP-006 identical plain 2D write-first group is poolable");

            // Persistent member: the whole group is refused (cross-frame contents).
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(), "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"," +
                "\"persistent\":true},\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 persistent member refuses the group");

            // Mipmapped member: refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(), "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"," +
                "\"mipmaps\":true},\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 mipmapped member refuses the group");

            // 3D member: refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(), "{\"_a\":{\"width\":64,\"height\":4096,\"format\":\"rgba16f\"," +
                "\"is3D\":true},\"_b\":{\"width\":64,\"height\":4096,\"format\":\"rgba16f\"," +
                "\"is3D\":true}}", SharedAlloc())).Contains("_a"),
                "GAP-006 3D members refuse the group");

            // Spec mismatch (format): refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(), "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba32f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 format-signature mismatch refuses the group");

            // Spec mismatch (authored dim form, same resolved size): refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(), "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":\"6.25%\",\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 dim-form mismatch refuses the group");

            // First touch is a read: refused (expects standalone zero-init contents).
            // Upstream removes the member from the group; the remainder drops below
            // two members, so NEITHER virtual pools.
            var readFirst = TexturePoolability.ComputePoolable(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{\"source\":\"_a\"},\"outputs\":{\"fragColor\":\"_b\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc()));
            Check(!readFirst.Contains("_a") && !readFirst.Contains("_b"),
                "GAP-006 first-touch-read member refuses the group");

            // Self-sampled member (the producing pass also samples it): refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{\"source\":\"_a\"},\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 self-sampled member is refused");

            // Scatter drawMode write: refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"drawMode\":\"points\",\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 drawMode scatter write is refused");

            // Blend write: refused.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"blend\":true,\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 blend write is refused");

            // Viewport without clear (95743621): refused — unwritten sub-region would
            // expose a group-mate's content.
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"viewport\":{\"width\":16,\"height\":16},\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 viewport write without clear is refused");

            // Viewport with a truthy clear: stays poolable (full overwrite).
            Check(TexturePoolability.ComputePoolable(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"viewport\":{\"width\":16,\"height\":16},\"clear\":true,\"inputs\":{}," +
                "\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                SharedAlloc())).Contains("_a"),
                "GAP-006 viewport write with clear:true stays poolable");

            // Viewport with falsy clear forms (false / 0 / null / absent) — all refuse,
            // matching the reference's `!pass.clear` truthiness.
            foreach (string falsy in new[] { "\"clear\":false", "\"clear\":0", "\"clear\":null", "" })
            {
                string clearKey = falsy.Length > 0 ? "," + falsy : "";
                Check(!TexturePoolability.ComputePoolable(PoolGraph(
                    "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                    "\"viewport\":{\"width\":16,\"height\":16}" + clearKey + ",\"inputs\":{}," +
                    "\"outputs\":{\"fragColor\":\"_a\"}}," +
                    "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                    "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]",
                    "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                    "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                    SharedAlloc())).Contains("_a"),
                    "GAP-006 viewport write with falsy clear refuses (" +
                    (falsy.Length > 0 ? falsy : "clear absent") + ")");
            }

            // Global surfaces never pool, and a single-member group is trivially standalone.
            var singles = TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(),
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_c\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                "{\"_a\":\"phys_0\",\"_b\":\"phys_0\",\"_c\":\"phys_1\"}"));
            Check(!singles.Contains("_c"), "GAP-006 single-member group is standalone");
            Check(!TexturePoolability.ComputePoolable(PoolGraph(
                SafePasses(),
                "{\"global_x_caState\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}," +
                "\"_b\":{\"width\":32,\"height\":32,\"format\":\"rgba16f\"}}",
                "{\"global_x_caState\":\"phys_0\",\"_b\":\"phys_0\"}")).Contains("global_x_caState"),
                "GAP-006 global surfaces are never pooled");
        }

        private static string SafePasses()
        {
            return "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}," +
                "{\"id\":\"p1\",\"passType\":\"effect\",\"progName\":\"probe\",\"program\":\"probe\"," +
                "\"inputs\":{},\"outputs\":{\"fragColor\":\"_b\"}}]";
        }

        private static string SharedAlloc()
        {
            return "{\"_a\":\"phys_0\",\"_b\":\"phys_0\"}";
        }

        // noisemaker@cf95f49c (shaders/tests/test_stateful_instances.js): a global_
        // texture that only one effect of a chain names, and that the effect writes,
        // is private state. Each further instance of the effect in the chain gets its
        // own state texture and sizing param; the first instance keeps the chain-scoped
        // IDs. Textures that different effects share, and read-only external buffers,
        // keep the chain scope.
        private static void TestStatefulInstanceState()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);
                Func<string, RenderGraph> build = chain =>
                    DslCompiler.Compile("search synth, mixer, filter, render\n" + chain + "\nrender(o0)\n", reg);

                foreach (string chain in new[]
                {
                    "reactionDiffusion(zoom: x4).blendMode(tex: reactionDiffusion(zoom: x16)).write(o0)",
                    "perlin().blendMode(tex: reactionDiffusion(zoom: x4)).blendMode(tex: reactionDiffusion(zoom: x16)).write(o0)"
                })
                {
                    RenderGraph graph = build(chain);
                    var nodes = StateInstances(graph, "reactionDiffusion", "global_rd_state", chain);
                    Check(nodes.Count == 2, chain + ": two reactionDiffusion instances");
                    if (nodes.Count != 2) continue;
                    Check(nodes[0].Texture == "global_rd_state_chain_0", chain + ": the first instance keeps the chain-scoped state");
                    Check(nodes[1].Texture == "global_rd_state_chain_0_" + nodes[1].NodeId, chain + ": the second instance owns node-scoped state");
                    string first = SizingParam(graph, nodes[0].Texture);
                    string second = SizingParam(graph, nodes[1].Texture);
                    Check(first == "zoom_chain_0", chain + ": the first instance keeps the chain-scoped zoom");
                    Check(second == "zoom_chain_0_" + nodes[1].NodeId, chain + ": the second instance sizes from its own zoom");
                    for (int index = 0; index < 2; index++)
                    {
                        string param = index == 0 ? first : second;
                        foreach (Pass pass in nodes[index].Passes)
                        {
                            Check(pass.ScopedParams != null && pass.ScopedParams.TryGetValue("zoom", out string scoped) && scoped == param,
                                chain + ": " + pass.Id + " maps zoom to " + param);
                            Check(UniformNumber(pass, param) == (index == 0 ? 4 : 16), chain + ": " + pass.Id + " carries its own zoom");
                        }
                    }
                }

                {
                    string chain = "perlin().watercolor().watercolor().write(o0)";
                    var nodes = StateInstances(build(chain), "watercolor", "global_wc_state", chain);
                    Check(nodes.Count == 2 && nodes[0].Texture == "global_wc_state_chain_0" &&
                          nodes[1].Texture == "global_wc_state_chain_0_" + nodes[1].NodeId,
                        chain + ": watercolor instances have independent ping-pong state");
                }

                foreach (string chain in new[]
                {
                    "reactionDiffusion(zoom: x4).blendMode(tex: cellularAutomata(zoom: x16)).write(o0)",
                    "perlin().blendMode(tex: reactionDiffusion(zoom: x4)).blendMode(tex: cellularAutomata(zoom: x16)).write(o0)"
                })
                {
                    RenderGraph graph = build(chain);
                    var rd = StateInstances(graph, "reactionDiffusion", "global_rd_state", chain);
                    var ca = StateInstances(graph, "cellularAutomata", "global_ca_state", chain);
                    Check(rd.Count == 1 && rd[0].Texture == "global_rd_state_chain_0", chain + ": reactionDiffusion keeps its chain-scoped state");
                    Check(ca.Count == 1 && ca[0].Texture == "global_ca_state_chain_0", chain + ": cellularAutomata keeps its chain-scoped state");
                    if (rd.Count != 1 || ca.Count != 1) continue;
                    string rdParam = SizingParam(graph, rd[0].Texture);
                    string caParam = SizingParam(graph, ca[0].Texture);
                    Check(rdParam == "zoom_chain_0", chain + ": the first effect to size from zoom keeps zoom_chain_0");
                    Check(caParam == "zoom_chain_0_" + ca[0].NodeId, chain + ": the other effect sizes from its own zoom");
                    foreach (Pass pass in ca[0].Passes)
                        Check(UniformNumber(pass, caParam) == 16, chain + ": " + pass.Id + " carries cellularAutomata's zoom");
                }

                foreach (string chain in new[]
                {
                    "perlin().loopBegin().loopEnd().write(o0)",
                    "perlin().loopBegin().loopEnd().loopBegin().loopEnd().write(o0)"
                })
                {
                    int accumulators = 0;
                    foreach (Pass pass in build(chain).Passes)
                    {
                        if (pass.Func == "loopBegin")
                        {
                            Check(pass.Inputs.TryGetValue("accumTex", out string accum) && accum == "global_accum_chain_0",
                                chain + ": " + pass.Id + " reads the shared accumulator");
                            accumulators++;
                        }
                        if (pass.Func == "loopEnd" && pass.Outputs.TryGetValue("fragColor", out string written) &&
                            written.StartsWith("global_", StringComparison.Ordinal))
                            Check(written == "global_accum_chain_0", chain + ": " + pass.Id + " writes the shared accumulator");
                    }
                    Check(accumulators > 0, chain + ": loopBegin passes are present");
                }

                {
                    string chain = "meshLoader().meshRender().meshRender().write(o0)";
                    RenderGraph graph = build(chain);
                    Pass loader = graph.Passes.Find(p => p.Func == "meshLoader");
                    var renderers = graph.Passes.FindAll(p => p.Func == "meshRender" && p.Inputs.ContainsKey("meshPositions"));
                    Check(loader != null && loader.Inputs.TryGetValue("positionsTex", out string positions) &&
                          positions == "global_mesh0_positions_chain_0" &&
                          loader.Inputs.TryGetValue("normalsTex", out string normals) && normals == "global_mesh0_normals_chain_0",
                        chain + ": meshLoader keeps the chain-scoped mesh buffers");
                    Check(renderers.Count == 2, chain + ": two meshRender draw passes");
                    foreach (Pass renderer in renderers)
                        Check(loader != null && renderer.Inputs["meshPositions"] == loader.Inputs["positionsTex"] &&
                              renderer.Inputs["meshNormals"] == loader.Inputs["normalsTex"],
                            chain + ": " + renderer.Id + " reads the loader's mesh buffers");
                }

                {
                    string chain = "reactionDiffusion(zoom: x4).blendMode(tex: reactionDiffusion()).blendMode(tex: reactionDiffusion(zoom: x16)).write(o0)";
                    RenderGraph graph = build(chain);
                    var nodes = StateInstances(graph, "reactionDiffusion", "global_rd_state", chain);
                    var textures = new HashSet<string>();
                    var parameters = new HashSet<string>();
                    foreach (var node in nodes)
                    {
                        textures.Add(node.Texture);
                        parameters.Add(SizingParam(graph, node.Texture));
                    }
                    Check(nodes.Count == 3 && textures.Count == 3 && parameters.Count == 3,
                        chain + ": each repeated instance owns its state and zoom");
                    double[] zooms = { 4, 8, 16 };
                    for (int index = 0; index < nodes.Count && index < 3; index++)
                    {
                        string param = SizingParam(graph, nodes[index].Texture);
                        foreach (Pass pass in nodes[index].Passes)
                            Check(UniformNumber(pass, param) == zooms[index], chain + ": " + pass.Id + " keeps its explicit or default zoom");
                    }
                }

                {
                    string chain = "meshLoader().write(o0)\nread(o0).meshRender().meshRender().write(o1)";
                    var renderers = build(chain).Passes.FindAll(p => p.Func == "meshRender" && p.Inputs.ContainsKey("meshPositions"));
                    Check(renderers.Count == 2, "mesh renderers in another chain: two meshRender draw passes");
                    foreach (Pass renderer in renderers)
                        Check(renderer.Inputs["meshPositions"] == "global_mesh0_positions_chain_1" &&
                              renderer.Inputs["meshNormals"] == "global_mesh0_normals_chain_1",
                            "mesh renderers in another chain: " + renderer.Id + " keeps the chain-scoped external buffers");
                }

                {
                    string chain = "perlin().write(o0)\nreactionDiffusion(zoom: x4).watercolor().write(o1)";
                    RenderGraph graph = build(chain);
                    var rd = StateInstances(graph, "reactionDiffusion", "global_rd_state", chain);
                    var wc = StateInstances(graph, "watercolor", "global_wc_state", chain);
                    Check(rd.Count == 1 && rd[0].Texture == "global_rd_state_chain_1", chain + ": a single reactionDiffusion keeps its ID");
                    Check(wc.Count == 1 && wc[0].Texture == "global_wc_state_chain_1", chain + ": a single watercolor keeps its ID");
                    Check(rd.Count == 1 && SizingParam(graph, rd[0].Texture) == "zoom_chain_1", chain + ": a single reactionDiffusion keeps zoom_chain_1");
                }
            }
            catch (Exception ex)
            {
                Check(false, "TestStatefulInstanceState: " + ex.Message);
            }
        }

        private sealed class StateInstance
        {
            public string NodeId;
            public string Texture;
            public readonly List<Pass> Passes = new List<Pass>();
        }

        // The instances of one effect in pass order, each with the one state texture
        // that all of its passes read or write.
        private static List<StateInstance> StateInstances(RenderGraph graph, string func, string statePrefix, string label)
        {
            var nodes = new List<StateInstance>();
            var textures = new Dictionary<string, HashSet<string>>();
            foreach (Pass pass in graph.Passes)
            {
                if (pass.Func != func) continue;
                StateInstance node = nodes.Find(n => n.NodeId == pass.NodeId);
                if (node == null)
                {
                    node = new StateInstance { NodeId = pass.NodeId };
                    nodes.Add(node);
                    textures[pass.NodeId] = new HashSet<string>();
                }
                node.Passes.Add(pass);
                foreach (var map in new[] { pass.Inputs, pass.Outputs })
                {
                    if (map == null) continue;
                    foreach (var kv in map)
                        if (kv.Value != null && kv.Value.StartsWith(statePrefix, StringComparison.Ordinal))
                            textures[pass.NodeId].Add(kv.Value);
                }
            }
            foreach (StateInstance node in nodes)
            {
                Check(textures[node.NodeId].Count == 1, label + ": all passes of " + node.NodeId + " use one state texture");
                foreach (string texture in textures[node.NodeId]) { node.Texture = texture; break; }
            }
            return nodes;
        }

        private static string SizingParam(RenderGraph graph, string texture)
        {
            return texture != null && graph.Textures.TryGetValue(texture, out TextureSpec spec) && spec.Width != null
                ? spec.Width.ScreenDivide : null;
        }

        private static double UniformNumber(Pass pass, string name)
        {
            return name != null && pass.Uniforms.TryGetValue(name, out UniformValue value) &&
                   value.Kind == UniformValueKind.Number ? value.Number : double.NaN;
        }

        private static RenderGraph PoolGraph(string passesJson, string texturesJson,
            string allocationsJson)
        {
            return RenderGraph.FromJson("{\"passes\":" + passesJson +
                ",\"textures\":" + texturesJson +
                ",\"allocations\":" + allocationsJson + "}");
        }

        private static RenderGraph CompileProbe(string body)
        {
            string source = "search synth\n" + body + "\nrender(o0)\n";
            return DslCompiler.Compile(source, ProbeRegistry());
        }

        private static void TestProgramCameraCompiler()
        {
            const string body = "\nautomationProbe().write(o0)";
            var invalid = new[]
            {
                ("camera(pos: [0, 0, 2], fov: 60)\ncamera(pos: [0, 0, 9], fov: 30)", "second declaration"),
                ("camera(pos: [osc(), 0, 5], fov: 500)", "fov must be between 0 and 179 degrees"),
                ("camera(near: 1001)", "far must be greater than near"),
                ("camera(target: [0, 0, 5])", "pos must not equal its target")
            };
            foreach (var (statement, expected) in invalid)
            {
                bool rejected = false;
                try
                {
                    CompileProbe(statement + body);
                }
                catch (CompileException error)
                {
                    rejected = error.ExpandErrors?.Exists(message => message.Contains(expected)) == true ||
                        error.Diagnostics?.Exists(diagnostic => diagnostic.Message.Contains(expected)) == true;
                }
                Check(rejected, "program camera rejects " + statement + " with " + expected);
            }

            ProgramCameraSpec camera = CompileProbe(
                "let lens = 30\ncamera(pos: [osc(), 1, 5], fov: lens)\nlet lens = 45" + body).Camera;
            Check(camera != null && camera.Bound.Contains("pos") && camera.Fov == 30 &&
                camera.Pos[1] == 1 && camera.Pos[2] == 5 &&
                camera.Bindings["pos"][0].Get("type").AsString == "Oscillator",
                "program camera keeps literal components and later fields when a component is bound");
        }

        private static EffectRegistry ProbeRegistry()
        {
            var reg = new EffectRegistry();
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Automation Probe\",\"namespace\":\"synth\"," +
                "\"func\":\"automationProbe\",\"starter\":true,\"globals\":{" +
                "\"amount\":{\"type\":\"float\",\"default\":0,\"uniform\":\"amount\"," +
                "\"min\":0,\"max\":100}},\"passes\":[{\"name\":\"render\"," +
                "\"program\":\"automationProbe\",\"inputs\":{},\"outputs\":{" +
                "\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Diag Filter\",\"namespace\":\"synth\"," +
                "\"func\":\"diagFilter\",\"starter\":false,\"globals\":{}," +
                "\"passes\":[{\"name\":\"render\"," +
                "\"program\":\"diagFilter\",\"inputs\":{\"source\":\"inputTex\"},\"outputs\":{" +
                "\"fragColor\":\"outputTex\"}}],\"textures\":{}}"));
            return reg;
        }

        // GAP-016 static effect preflight (noisemaker@12b4d74f): GraphPreflight
        // reports, before any pipeline init, the device-limit format changes the
        // runtime will perform — predicted ApplyMrtFormatBudget demotions
        // (sharing the byte table and walk with the pipeline) and predicted
        // volumeSize clamps (this port's maxTextureSize enforcement) — without
        // mutating the graph or throwing on malformed input. Upstream's
        // per-backend authorability has no Unity equivalent (single HLSL
        // backend; ValidatePrograms already refuses unresolvable programs).
        private static void TestGap016GraphPreflight()
        {
            // Byte table parity with the pipeline's budget accounting.
            Check(GraphPreflight.MrtFormatBytes("rgba32f") == 16, "GAP-016 rgba32f costs 16");
            Check(GraphPreflight.MrtFormatBytes("rgba32float") == 16, "GAP-016 rgba32float costs 16");
            Check(GraphPreflight.MrtFormatBytes("rgba8") == 4, "GAP-016 rgba8 costs 4");
            Check(GraphPreflight.MrtFormatBytes("rgba8unorm") == 4, "GAP-016 rgba8unorm costs 4");
            Check(GraphPreflight.MrtFormatBytes(null) == 8, "GAP-016 unlisted format costs 8");
            Check(GraphPreflight.MrtFormatBytes("rgba16f") == 8, "GAP-016 rgba16f costs 8");

            const string mrtPasses = "[{\"id\":\"mrt0\",\"passType\":\"effect\"," +
                "\"progName\":\"probe\",\"program\":\"probe\",\"inputs\":{}," +
                "\"outputs\":{\"fragColor\":\"_a\",\"color1\":\"_b\"}}]";
            const string mrtTextures = "{\"_a\":{\"width\":32,\"height\":32," +
                "\"format\":\"rgba32f\"},\"_b\":{\"width\":32,\"height\":32," +
                "\"format\":\"rgba32f\"}}";

            // 32 bytes/sample > 24 budget: exactly the TRAILING attachment is
            // demoted, and the prediction never mutates the graph.
            RenderGraph mrt = PoolGraph(mrtPasses, mrtTextures, "{}");
            var report = GraphPreflight.Preflight(mrt, 0, 24);
            Check(report.FormatChanges.Count == 1, "GAP-016 trailing-only demotion count");
            GraphPreflightFormatChange change = report.FormatChanges[0];
            Check(change.Texture == "_b" && change.From == "rgba32f" &&
                change.To == "rgba16f" && change.Budget == 24 && change.Total == 32 &&
                change.Pass == "mrt0", "GAP-016 trailing demotion record");
            Check(mrt.Textures["_a"].Format == "rgba32f" &&
                mrt.Textures["_b"].Format == "rgba32f", "GAP-016 preflight is read-only");
            // Applying the predictions reproduces the runtime's final formats
            // exactly, and a re-prediction over the applied graph is empty
            // (prediction and runtime stay in lockstep by construction).
            mrt.Textures["_b"].Format = change.To;
            Check(GraphPreflight.Preflight(mrt, 0, 24).FormatChanges.Count == 0,
                "GAP-016 applied graph re-predicts clean");

            // 32 > 16: both attachments demoted (walk from the trailing end).
            var both = GraphPreflight.Preflight(PoolGraph(mrtPasses, mrtTextures, "{}"), 0, 16);
            Check(both.FormatChanges.Count == 2 &&
                both.FormatChanges[0].Texture == "_b" &&
                both.FormatChanges[1].Texture == "_a" &&
                both.FormatChanges[1].Total == 24, "GAP-016 both trailing demotions");

            // Under budget: no changes.
            Check(GraphPreflight.Preflight(PoolGraph(mrtPasses, mrtTextures, "{}"),
                0, 32).FormatChanges.Count == 0, "GAP-016 under-budget pass unchanged");
            // No budget (0 = no device limit): nothing predicted.
            Check(GraphPreflight.Preflight(PoolGraph(mrtPasses, mrtTextures, "{}"),
                0, 0).FormatChanges.Count == 0, "GAP-016 absent budget predicts nothing");

            // Single-attachment pass: never demoted.
            Check(GraphPreflight.Preflight(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\"," +
                "\"program\":\"probe\",\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32,\"format\":\"rgba32f\"}}", "{}"),
                0, 8).FormatChanges.Count == 0, "GAP-016 single-attachment pass never demoted");

            // Malformed input: missing texture spec and missing pass list are
            // skipped / empty, never thrown.
            GraphPreflight.Preflight(PoolGraph(
                "[{\"id\":\"p0\",\"passType\":\"effect\",\"progName\":\"probe\"," +
                "\"program\":\"probe\",\"inputs\":{},\"outputs\":{\"fragColor\":\"_x\"}}]",
                "{}", "{}"), 0, 8);
            GraphPreflight.Preflight(null, 4096, 32);

            // Predicted volumeSize clamps (this port's maxTextureSize
            // enforcement): 5000x5000 under a 4096 limit clamps to 64
            // (64x64 = 4096); named/non-volume/boolean uniforms are not clamps.
            var clamps = GraphPreflight.Preflight(PoolGraph(
                "[{\"id\":\"v0\",\"passType\":\"effect\",\"progName\":\"probe\"," +
                "\"program\":\"probe\",\"inputs\":{}," +
                "\"outputs\":{\"fragColor\":\"_a\"}," +
                "\"uniforms\":{\"volumeSize\":5000,\"volumeSize_node_3\":5000," +
                "\"screenScale\":5000,\"other\":\"x\"}}]",
                "{\"_a\":{\"width\":32,\"height\":32}}", "{}"), 4096, 0);
            Check(clamps.Clamps.Count == 2 &&
                clamps.Clamps[0].Field == "volumeSize" &&
                clamps.Clamps[0].Requested == 5000 && clamps.Clamps[0].Limit == 4096 &&
                clamps.Clamps[0].Pass == "v0" &&
                clamps.Clamps[1].Field == "volumeSize_node_3", "GAP-016 volumeSize clamps");
            Check(GraphPreflight.ClampVolumeSizeValue(4096, 5000) == 64,
                "GAP-016 clamp walk picks the largest fitting power of two");
            Check(GraphPreflight.ClampVolumeSizeValue(4096, 64) == 64,
                "GAP-016 fitting value is untouched");
            Check(GraphPreflight.ClampVolumeSizeValue(0, 5000) == 5000,
                "GAP-016 unknown max texture size clamps nothing");

            // Clamp prediction agrees with the runtime's numeric core and
            // leaves the uniform values untouched.
            RenderGraph vgraph = PoolGraph(
                "[{\"id\":\"v0\",\"passType\":\"effect\",\"progName\":\"probe\"," +
                "\"program\":\"probe\",\"inputs\":{},\"outputs\":{\"fragColor\":\"_a\"}," +
                "\"uniforms\":{\"volumeSize\":5000}}]",
                "{\"_a\":{\"width\":32,\"height\":32}}", "{}");
            GraphPreflight.Preflight(vgraph, 4096, 0);
            Check(vgraph.Passes[0].Uniforms["volumeSize"].Number == 5000,
                "GAP-016 clamp prediction does not mutate uniforms");
        }

        // vec2(x, y) resolves on a vec2 parameter, and vec3/vec4 constructors
        // resolve on a color parameter independently of the default length
        // (the loader registers vec4 globals as `color`). Wrong component
        // counts, keyword args, and non-finite elements emit S002 and fall
        // back to the default.
        private static void TestVec2Vec4CallArgs()
        {
            var reg = new EffectRegistry();
            reg.Register(JsonValue.Parse(
                "{\"name\":\"Vec Probe\",\"namespace\":\"synth\",\"func\":\"vecProbe\",\"starter\":false," +
                "\"globals\":{" +
                "\"size2\":{\"type\":\"vec2\",\"default\":[1024,1024],\"uniform\":\"size2\"}," +
                "\"tint4\":{\"type\":\"color\",\"default\":[0,0,1,1],\"uniform\":\"tint4\"}," +
                "\"bg3\":{\"type\":\"color\",\"default\":[1,1,1],\"uniform\":\"bg3\"}}," +
                "\"passes\":[]}"));

            (string source, string param, double[] expected, int expectedS002)[] cases =
            {
                ("search synth\nvecProbe(size2: vec2(1, 2)).write(o0)", "size2", new[] { 1.0, 2.0 }, 0),
                ("search synth\nvecProbe(vec2(3, 4)).write(o0)", "size2", new[] { 3.0, 4.0 }, 0),
                ("search synth\nvecProbe(tint4: vec4(0.25, 0.5, 0.75, 1)).write(o0)", "tint4", new[] { 0.25, 0.5, 0.75, 1.0 }, 0),
                ("search synth\nvecProbe(size2: vec2(1, 2, 3)).write(o0)", "size2", new[] { 1024.0, 1024.0 }, 1),
                ("search synth\nvecProbe(size2: vec3(1, 2, 3)).write(o0)", "size2", new[] { 1024.0, 1024.0 }, 1),
                ("search synth\nvecProbe(size2: vec4(1, 2, 3, 4)).write(o0)", "size2", new[] { 1024.0, 1024.0 }, 1),
                ("search synth\nvecProbe(size2: vec2(1 / 0, 2)).write(o0)", "size2", new[] { 1024.0, 1024.0 }, 1),
                ("search synth\nvecProbe(size2: vec2(x: 1, y: 2)).write(o0)", "size2", new[] { 1024.0, 1024.0 }, 1),
                ("search synth\nvecProbe(bg3: vec4(1, 1, 1, 1)).write(o0)", "bg3", new[] { 1.0, 1.0, 1.0, 1.0 }, 0),
                ("search synth\nvecProbe(tint4: vec3(0.25, 0.5, 0.75)).write(o0)", "tint4", new[] { 0.25, 0.5, 0.75 }, 0),
                ("search synth\nvecProbe(bg3: vec2(1, 1)).write(o0)", "bg3", new[] { 1.0, 1.0, 1.0 }, 1)
            };

            foreach (var item in cases)
            {
                try
                {
                    var result = Validator.Validate(Parser.Parse(Lexer.Lex(item.source), reg), reg);
                    int s002 = 0;
                    foreach (var diagnostic in result.Diagnostics)
                        if (diagnostic.Code == "S002") s002++;
                    Check(s002 == item.expectedS002,
                        $"vec2/vec4 S002 count {s002} == {item.expectedS002} for " + item.source);
                    Step step = null;
                    foreach (var s in result.Plans[0].Chain)
                        if (s.Op == "synth.vecProbe") step = s;
                    Check(step != null, "vec2/vec4 vecProbe step present for " + item.source);
                    if (step != null)
                    {
                        ArgValue arg = step.Args.Get(item.param);
                        Check(arg != null && arg.Kind == ArgKind.NumberArray,
                            $"vec2/vec4 '{item.param}' resolves to a number array for " + item.source);
                        if (arg != null && arg.Kind == ArgKind.NumberArray)
                        {
                            bool equal = arg.NumberArray.Count == item.expected.Length;
                            for (int i = 0; equal && i < item.expected.Length; i++)
                                equal = arg.NumberArray[i] == item.expected[i];
                            Check(equal, $"vec2/vec4 '{item.param}' components for " + item.source);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Check(false, "vec2/vec4 case compiled: " + item.source + " (" + ex.Message + ")");
                }
            }
        }

        // GAP-060: the program `seed <uint32>` directive, and the derived seeds the
        // reference compiler gives `seed` and `inheritsSeed: true` parameters
        // (parser.js parseSeedDirective, validator.js programSeed/inheritable).
        private static void TestProgramSeedDirective()
        {
            try
            {
                string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
                if (!Directory.Exists(effectsDir))
                {
                    effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
                }
                var reg = EffectRegistry.LoadFromDirectory(effectsDir);

                // Parser: a top-level `seed` directive, not a call statement.
                ProgramNode parsed = Parser.Parse(
                    Lexer.Lex("search synth, points, render\nseed 1234\nnoise().write(o0)\nrender(o0)\n"), reg);
                Check(parsed.Seed != null && parsed.Seed.Value == 1234.0, "seed directive parses to 1234");

                // `seed(` is a call, not a directive.
                ProgramNode seedCall = Parser.Parse(
                    Lexer.Lex("search synth\nseed(1).write(o0)\nrender(o0)\n"), reg);
                Check(seedCall.Seed == null && seedCall.Plans.Count == 1, "seed( is a call, not a directive");

                ProgramNode callSeed = Parser.Parse(
                    Lexer.Lex("search synth, points, render\nnoise().write(o0)\nrender(o0)\n"), reg);
                Check(callSeed.Seed == null, "a program without a seed directive has no program seed");

                ExpectDslError("search synth\nseed 1\nseed 2\nnoise().write(o0)\nrender(o0)\n",
                    "Only one seed directive is allowed per program", "duplicate seed directive");
                ExpectDslError("search synth\nnoise().write(o0)\nseed 1\nrender(o0)\n",
                    "'seed' directive must appear before other statements", "seed directive after a statement");
                ExpectDslError("seed 1\nsearch synth\nnoise().write(o0)\nrender(o0)\n",
                    "'seed' directive must follow the search directive", "seed directive before search");
                ExpectDslError("search synth\nseed 1.5\nnoise().write(o0)\nrender(o0)\n",
                    "The seed must be a whole number from 0 to 4294967295", "fractional seed");
                ExpectDslError("search synth\nseed 4294967296\nnoise().write(o0)\nrender(o0)\n",
                    "The seed must be a whole number from 0 to 4294967295", "seed above uint32");

                // EffectRegistry loads inheritsSeed from the effect definition.
                OpSpec lifeSpec = reg.GetOp("points.life");
                ParamDef lifeMatrixSeed = null;
                if (lifeSpec != null) foreach (ParamDef def in lifeSpec.Args) if (def.Name == "matrixSeed") lifeMatrixSeed = def;
                Check(lifeMatrixSeed != null && lifeMatrixSeed.InheritsSeed, "points.life matrixSeed loads inheritsSeed");
                OpSpec noiseSpec = reg.GetOp("synth.noise");
                ParamDef noiseSeedDef = null;
                if (noiseSpec != null) foreach (ParamDef def in noiseSpec.Args) if (def.Name == "seed") noiseSeedDef = def;
                Check(noiseSeedDef != null && !noiseSeedDef.InheritsSeed, "synth.noise seed keeps inheritsSeed false");

                // Acceptance: the reference oracle's derived seeds.
                string source = "search synth, points, render\nseed 1234\nnoise().pointsEmit().life().pointsRender().write(o0)\nrender(o0)\n";
                RenderGraph graph = DslCompiler.Compile(source, reg);
                double? noiseSeed = null, lifeSeed = null, lifeMatrixSeedValue = null;
                foreach (Pass pass in graph.Passes)
                {
                    UniformValue value;
                    if (pass.Func == "noise" && pass.Uniforms.TryGetValue("seed", out value)) noiseSeed = value.Number;
                    if (pass.Func == "life")
                    {
                        if (pass.Uniforms.TryGetValue("seed", out value)) lifeSeed = value.Number;
                        if (pass.Uniforms.TryGetValue("matrixSeed", out value)) lifeMatrixSeedValue = value.Number;
                    }
                }
                Check(noiseSeed.HasValue && noiseSeed.Value == 84.0, "program seed 1234 derives noise seed 84 (got " + noiseSeed + ")");
                Check(lifeSeed.HasValue && lifeSeed.Value == 81.0, "program seed 1234 derives life seed 81 (got " + lifeSeed + ")");
                Check(lifeMatrixSeedValue.HasValue && lifeMatrixSeedValue.Value == 935.0, "program seed 1234 derives life matrixSeed 935 (got " + lifeMatrixSeedValue + ")");

                // An authored value wins over the derived seed.
                string authored = "search synth, points, render\nseed 1234\nnoise(seed: 7).pointsEmit().life(matrixSeed: 5).pointsRender().write(o0)\nrender(o0)\n";
                RenderGraph authoredGraph = DslCompiler.Compile(authored, reg);
                double? authoredNoiseSeed = null, authoredMatrixSeed = null;
                foreach (Pass pass in authoredGraph.Passes)
                {
                    UniformValue value;
                    if (pass.Func == "noise" && pass.Uniforms.TryGetValue("seed", out value)) authoredNoiseSeed = value.Number;
                    if (pass.Func == "life" && pass.Uniforms.TryGetValue("matrixSeed", out value)) authoredMatrixSeed = value.Number;
                }
                Check(authoredNoiseSeed.HasValue && authoredNoiseSeed.Value == 7.0, "authored noise seed 7 is preserved (got " + authoredNoiseSeed + ")");
                Check(authoredMatrixSeed.HasValue && authoredMatrixSeed.Value == 5.0, "authored life matrixSeed 5 is preserved (got " + authoredMatrixSeed + ")");

                // Without a directive the definition defaults stay.
                string plain = "search synth, points, render\nnoise().pointsEmit().life().pointsRender().write(o0)\nrender(o0)\n";
                RenderGraph plainGraph = DslCompiler.Compile(plain, reg);
                double? plainNoiseSeed = null, plainMatrixSeed = null;
                foreach (Pass pass in plainGraph.Passes)
                {
                    UniformValue value;
                    if (pass.Func == "noise" && pass.Uniforms.TryGetValue("seed", out value)) plainNoiseSeed = value.Number;
                    if (pass.Func == "life" && pass.Uniforms.TryGetValue("matrixSeed", out value)) plainMatrixSeed = value.Number;
                }
                Check(plainNoiseSeed.HasValue && plainNoiseSeed.Value == 1.0, "no directive keeps noise seed default 1 (got " + plainNoiseSeed + ")");
                Check(plainMatrixSeed.HasValue && plainMatrixSeed.Value == 42.0, "no directive keeps life matrixSeed default 42 (got " + plainMatrixSeed + ")");

                // A let's element draws under the let's key (reference 31).
                string letSource = "search synth, points, render\nseed 1234\nlet n = noise()\nn().pointsEmit().life().pointsRender().write(o0)\nrender(o0)\n";
                RenderGraph letGraph = DslCompiler.Compile(letSource, reg);
                double? letNoiseSeed = null, letMatrixSeed = null;
                foreach (Pass pass in letGraph.Passes)
                {
                    UniformValue value;
                    if (pass.Func == "noise" && pass.Uniforms.TryGetValue("seed", out value)) letNoiseSeed = value.Number;
                    if (pass.Func == "life" && pass.Uniforms.TryGetValue("matrixSeed", out value)) letMatrixSeed = value.Number;
                }
                Check(letNoiseSeed.HasValue && letNoiseSeed.Value == 31.0, "a let's noise draws seed 31 (got " + letNoiseSeed + ")");
                Check(letMatrixSeed.HasValue && letMatrixSeed.Value == 935.0, "a let does not move life matrixSeed 935 (got " + letMatrixSeed + ")");

                // An element passed as a surface value draws under that value's key
                // (reference 85 for the inline noise; the starter keeps 84).
                string valueSource = "search synth, mixer, render\nseed 1234\nnoise().channelCombine(rTex: noise(), gTex: read(o1), bTex: read(o2)).write(o0)\nrender(o0)\n";
                RenderGraph valueGraph = DslCompiler.Compile(valueSource, reg);
                var valueSeeds = new List<double>();
                foreach (Pass pass in valueGraph.Passes)
                {
                    UniformValue value;
                    if (pass.Func == "noise" && pass.Uniforms.TryGetValue("seed", out value)) valueSeeds.Add(value.Number);
                }
                valueSeeds.Sort();
                Check(valueSeeds.Count == 2 && valueSeeds[0] == 84.0 && valueSeeds[1] == 85.0,
                    "a surface value's noise draws seed 85 beside the starter's 84 (got " + string.Join(",", valueSeeds) + ")");

                // Direct and nested surface-argument effects draw under migration-origin
                // op and parameter names (pinned reference migration-entries.js).
                Func<string, string, List<double>> collectSeeds = (dsl, funcName) =>
                {
                    RenderGraph g = DslCompiler.Compile(dsl, reg);
                    var found = new List<double>();
                    foreach (Pass pass in g.Passes)
                    {
                        UniformValue val;
                        if (pass.Func == funcName && pass.Uniforms.TryGetValue("seed", out val))
                            found.Add(val.Number);
                    }
                    return found;
                };

                List<double> blendDirect = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise().blendMode(noise()).write(o0)\nrender(o0)\n", "noise");
                Check(blendDirect.Count == 2 && blendDirect[0] == 84.0 && blendDirect[1] == 32.0,
                    "seed 5 noise().blendMode(noise()) gives [84, 32] (got [" + string.Join(",", blendDirect) + "])");

                List<double> blendKw = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise().blendMode(blendTex: noise()).write(o0)\nrender(o0)\n", "noise");
                Check(blendKw.Count == 2 && blendKw[0] == 84.0 && blendKw[1] == 32.0,
                    "seed 5 noise().blendMode(blendTex: noise()) gives [84, 32] (got [" + string.Join(",", blendKw) + "])");

                List<double> blendNested = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise().blendMode(noise().blendMode(noise())).write(o0)\nrender(o0)\n", "noise");
                Check(blendNested.Count == 3 && blendNested[0] == 84.0 && blendNested[1] == 32.0 && blendNested[2] == 21.0,
                    "seed 5 nested blendMode surface args give [84, 32, 21] (got [" + string.Join(",", blendNested) + "])");

                List<double> blendChainNoise = collectSeeds(
                    "search synth, mixer, filter\nseed 5\nnoise().blendMode(noise().kaleido()).write(o0)\nrender(o0)\n", "noise");
                List<double> blendChainKaleido = collectSeeds(
                    "search synth, mixer, filter\nseed 5\nnoise().blendMode(noise().kaleido()).write(o0)\nrender(o0)\n", "kaleido");
                Check(blendChainNoise.Count == 2 && blendChainNoise[0] == 84.0 && blendChainNoise[1] == 32.0
                    && blendChainKaleido.Count == 1 && blendChainKaleido[0] == 45.0,
                    "seed 5 noise().blendMode(noise().kaleido()) gives noise=[84, 32] kaleido=[45] (got noise=["
                    + string.Join(",", blendChainNoise) + "] kaleido=[" + string.Join(",", blendChainKaleido) + "])");

                List<double> coalesceDirect = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise().coalesce(noise()).write(o0)\nrender(o0)\n", "noise");
                Check(coalesceDirect.Count == 2 && coalesceDirect[0] == 84.0 && coalesceDirect[1] == 26.0,
                    "seed 5 noise().coalesce(noise()) uses classicNoisedeck.coalesce/tex -> [84, 26] (got ["
                    + string.Join(",", coalesceDirect) + "])");

                List<double> distortionDirect = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise().distortion(noise()).write(o0)\nrender(o0)\n", "noise");
                Check(distortionDirect.Count == 2 && distortionDirect[0] == 84.0 && distortionDirect[1] == 62.0,
                    "seed 5 noise().distortion(noise()) uses mixer.distortion/tex -> [84, 62] (got ["
                    + string.Join(",", distortionDirect) + "])");

                List<double> cellRefractSeeds = collectSeeds(
                    "search synth, filter\nseed 5\nnoise().cellRefract().write(o0)\nrender(o0)\n", "cellRefract");
                Check(cellRefractSeeds.Count == 1 && cellRefractSeeds[0] == 71.0,
                    "seed 5 cellRefract draws under classicNoisedeck.cellRefract -> 71 (got ["
                    + string.Join(",", cellRefractSeeds) + "])");

                List<double> kaleidoSeeds = collectSeeds(
                    "search synth, filter\nseed 5\nnoise().kaleido().write(o0)\nrender(o0)\n", "kaleido");
                Check(kaleidoSeeds.Count == 1 && kaleidoSeeds[0] == 91.0,
                    "seed 5 kaleido draws under classicNoisedeck.kaleido -> 91 (got ["
                    + string.Join(",", kaleidoSeeds) + "])");

                List<double> letBlend = collectSeeds(
                    "search synth, mixer\nseed 5\nlet m = blendMode(noise())\nnoise().m().write(o0)\nrender(o0)\n", "noise");
                Check(letBlend.Count == 2 && letBlend[0] == 42.0 && letBlend[1] == 54.0,
                    "seed 5 let m = blendMode(noise()) gives [42, 54] (got [" + string.Join(",", letBlend) + "])");

                List<double> letBlendAlias = collectSeeds(
                    "search synth, mixer\nseed 5\nlet m = blendMode(tex: noise())\nnoise().m().write(o0)\nrender(o0)\n", "noise");
                Check(letBlendAlias.Count == 2 && letBlendAlias[0] == 42.0 && letBlendAlias[1] == 54.0,
                    "seed 5 let m = blendMode(tex: noise()) gives [42, 54] (got [" + string.Join(",", letBlendAlias) + "])");

                List<double> threeDeep = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise().blendMode(noise().distortion(noise().coalesce(noise()))).write(o0)\nrender(o0)\n", "noise");
                Check(threeDeep.Count == 4 && threeDeep[0] == 84.0 && threeDeep[1] == 32.0
                    && threeDeep[2] == 89.0 && threeDeep[3] == 17.0,
                    "seed 5 3-deep nested surface args give [84, 32, 89, 17] (got [" + string.Join(",", threeDeep) + "])");

                List<double> idBlend = collectSeeds(
                    "search synth, mixer\nseed 5\nnoise(_id: \"outer\").blendMode(blendTex: noise(), _id: \"m\").write(o0)\nrender(o0)\n", "noise");
                Check(idBlend.Count == 2 && idBlend[0] == 27.0 && idBlend[1] == 81.0,
                    "seed 5 blendMode with _id gives [27, 81] (got [" + string.Join(",", idBlend) + "])");

                List<double> billboardSprite = collectSeeds(
                    "search synth, points, render\nseed 5\nnoise().pointsEmit().pointsBillboardRender(spriteTex: noise()).write(o0)\nrender(o0)\n", "noise");
                Check(billboardSprite.Count == 2 && billboardSprite[0] == 84.0 && billboardSprite[1] == 22.0,
                    "seed 5 pointsBillboardRender(spriteTex: noise()) gives [84, 22] (got [" + string.Join(",", billboardSprite) + "])");

                List<double> caSeedTex = collectSeeds(
                    "search synth\nseed 5\ncellularAutomata(seedTex: noise()).write(o0)\nrender(o0)\n", "noise");
                Check(caSeedTex.Count == 1 && caSeedTex[0] == 56.0,
                    "seed 5 cellularAutomata(seedTex: noise()) gives [56] (got [" + string.Join(",", caSeedTex) + "])");

                ValidateResult Element(string body) => Validator.Validate(Parser.Parse(Lexer.Lex(
                    "search synth, mixer, points, render\n" + body + ".write(o0)\nrender(o0)\n"), reg), reg);
                foreach (var item in new[] {
                    (body: "noise(_seed: 0)", own: 0.0, draw: 86.0),
                    (body: "noise(_seed: 4294967295)", own: 4294967295.0, draw: 17.0),
                    (body: "noise(_seed: 4)", own: 4.0, draw: 79.0),
                    (body: "seed 1234; noise(_seed: 4, _id: \"test\")", own: 4.0, draw: 79.0),
                    (body: "noise(_seed: 4, seed: 7)", own: 4.0, draw: 7.0),
                    (body: "let n = noise(_seed: 4); n()", own: 4.0, draw: 79.0),
                    (body: "let n = noise(_seed: 3); n(_seed: 4)", own: 4.0, draw: 79.0),
                    (body: "let k = 4; let n = noise(_seed: k); n()", own: 4.0, draw: 79.0)
                })
                {
                    var element = Element(item.body);
                    var args = element.Plans[0].Chain[0].Args;
                    Check(element.Diagnostics.Count == 0 && args.Get("_seed")?.Number == item.own
                        && args.Get("seed")?.Number == item.draw, "element seed: " + item.body);
                }
                foreach (string invalid in new[] { "-1", "0.5", "4294967296", "1 / 0", "\"4\"", "true", "time" })
                {
                    var bad = Element("noise(_seed: " + invalid + ")");
                    Check(bad.Diagnostics.Count == 1 && bad.Diagnostics[0].Code == "S012"
                        && bad.Diagnostics[0].Severity == DiagnosticSeverity.Error
                        && bad.Plans[0].Chain[0].Args.Get("_seed") == null, "invalid element seed: " + invalid);
                }
                var negative = Element("noise(_seed: -1)").Diagnostics[0];
                Check(negative.Line == 2 && negative.Column == 15 && negative.Identifier == "-1",
                    "an invalid literal points to its value");
                var name = Element("let k = 4; noise(_seed: k)");
                Check(name.Diagnostics.Count == 1 && name.Diagnostics[0].Code == "S012",
                    "a bare name is not a literal element seed");
                foreach (string random in new[] { "randInt(0, 9)", "[rand()]", "vec2(rand(), 2)", "rand() + 1", "-randInt(0, 3) * 2" })
                {
                    var bad = Element("noise(_seed: " + random + ")");
                    Check(bad.Diagnostics.Count == 1 && bad.Diagnostics[0].Code == "S013"
                        && bad.Diagnostics[0].Line == 2 && bad.Diagnostics[0].Column == 1, "random element seed: " + random);
                }
                var lifetime = collectSeeds("search synth\nseed 1234\nnoise(_seed: 4).noise().write(o0)\nrender(o0)\n", "noise");
                Check(lifetime.Count == 2 && lifetime[0] == 79 && lifetime[1] == 30, "a sibling resumes the program seed");
                var nested = collectSeeds("search synth, mixer, render\nnoise().channelCombine(_seed: 4, rTex: noise(), gTex: noise(_seed: 5), bTex: read(o2)).write(o0)\nrender(o0)\n", "noise");
                Check(nested.Count == 3 && nested[0] == 1 && nested[1] == 33 && nested[2] == 61,
                    "surface values inherit their element's seed or restart with their own");
                var life = Element("noise().pointsEmit().life(_seed: 9).pointsRender()");
                Check(life.Diagnostics.Count == 0 && life.Plans[0].Chain[2].Args.Get("matrixSeed")?.Number == 969,
                    "element seed supplies inherited matrixSeed");

                // The draw primitives match the reference fixtures.
                Check(SeededDraw.Mix32(0u) == 1684164658u, "SeededDraw.Mix32(0)");
                Check(SeededDraw.Fnv1a32("synth.noise@noise_1/seed/inherit") == 1077248961u,
                    "SeededDraw.Fnv1a32(seed key)");
                Check(SeededDraw.DrawU32(1234u, "points.life@life_1/matrixSeed/inherit") == 61464337u,
                    "SeededDraw.DrawU32(life matrixSeed key)");
            }
            catch (Exception ex)
            {
                Check(false, "TestProgramSeedDirective: " + ex.Message);
            }
        }

        private static void ExpectDslError(string source, string expectedMessage, string label)
        {
            string message = null;
            try { Parser.Parse(Lexer.Lex(source), new EffectRegistry()); }
            catch (DslSyntaxError error) { message = error.Message; }
            Check(message != null && message.StartsWith(expectedMessage, StringComparison.Ordinal),
                label + " (got: " + (message ?? "no error") + ")");
        }

        private static void TestContracts2x()
        {
            // 1. UintMath bit-exact 32-bit unsigned integer hash, random, and lattice vectors
            (uint inp, uint expOut, double expUnorm)[] hash32 = {
                (0u, 129708002u, 0.030199944972991943),
                (1u, 2831084092u, 0.6591631174087524),
                (42u, 1223963391u, 0.28497612476348877),
                (1337u, 3761346165u, 0.8757566213607788),
                (2147483647u, 3919530446u, 0.9125867486000061),
                (2147483648u, 566699590u, 0.13194501399993896),
                (3735928559u, 1730779506u, 0.40297847986221313),
                (4294967295u, 3861530882u, 0.8990827202796936)
            };
            foreach (var v in hash32)
            {
                Check(UintMath.HashU32(v.inp) == v.expOut, "UintMath.HashU32(" + v.inp + ")");
                Check((double)UintMath.HashToUnorm(v.expOut) == v.expUnorm, "UintMath.HashToUnorm(" + v.expOut + ")");
            }
            Check(UintMath.HashUvec2(0u, 0u) == 817759070u, "UintMath.HashUvec2(0,0)");
            Check(UintMath.HashUvec2(4294967295u, 2147483648u) == 2323923399u, "UintMath.HashUvec2(max,hi)");
            Check(UintMath.HashUvec3(17u, 31u, 63u) == 3736070669u, "UintMath.HashUvec3");
            Check(UintMath.HashUvec4(4294967295u, 0u, 2147483648u, 1u) == 604163281u, "UintMath.HashUvec4");
            var pcg = UintMath.Pcg3d(4294967295u, 2147483648u, 2147483647u);
            Check(pcg.x == 1742533250u && pcg.y == 1239973399u && pcg.z == 268536087u, "UintMath.Pcg3d");
            Check(UintMath.CellHash2(-123, 456, 42u) == 944083597u, "UintMath.CellHash2");
            Check(UintMath.CellHash3(-1, -2, -3, 7u) == 2712296320u, "UintMath.CellHash3");
            Check(UintMath.SeedU32(-42) == 4294967254u, "UintMath.SeedU32(-42)");
            Check(UintMath.RandU32(42u, 7u) == 2386313513u, "UintMath.RandU32");
            Check(BitConverter.SingleToInt32Bits(UintMath.RandF32(42u, 7u)) == 1057897537, "UintMath.RandF32 bits");
            Check(UintMath.LatticeI32(-0.01) == -1 && UintMath.LatticeI32(-2.1) == -3, "UintMath.LatticeI32");

            // 2. DiscreteInt Math.round + round-before-clamp + S016 refusal
            Check(DiscreteInt.JsRound(0.5) == 1.0, "JsRound(0.5)");
            Check(DiscreteInt.JsRound(-0.5) == 0.0, "JsRound(-0.5)");
            Check(DiscreteInt.JsRound(-1.5) == -1.0, "JsRound(-1.5)");
            Check(DiscreteInt.JsRound(-2.5) == -2.0, "JsRound(-2.5)");
            Check(DiscreteInt.JsRound(2.5) == 3.0, "JsRound(2.5)");
            Check(DiscreteInt.JsRound(0.49999999999999994) == 0.0, "JsRound(0.5 - ulp)");
            Check(!DiscreteInt.Coerce(double.PositiveInfinity).Ok, "DiscreteInt rejects +Inf");
            Check(!DiscreteInt.Coerce(double.NaN).Ok, "DiscreteInt rejects NaN");
            Check(!DiscreteInt.Coerce(16777216.0).Ok, "DiscreteInt rejects 2^24");
            Check(!DiscreteInt.Coerce(-16777216.0).Ok, "DiscreteInt rejects -2^24");
            Check(DiscreteInt.Coerce(16777215.0).Ok, "DiscreteInt accepts 2^24 - 1");
            var coercePosBoundary = DiscreteInt.Coerce(16777215.5, 1.0, 8.0);
            Check(!coercePosBoundary.Ok && coercePosBoundary.Rounded == 16777216.0 && coercePosBoundary.Reason == "out_of_exact_range",
                "DiscreteInt rejects 16777215.5 before clamp");
            var coerceNegHalf = DiscreteInt.Coerce(-16777215.5);
            var coerceNegInt = DiscreteInt.Coerce(-16777215.0);
            Check(coerceNegHalf.Ok && coerceNegInt.Ok && coerceNegHalf.Value == coerceNegInt.Value && coerceNegHalf.Value == -16777215.0 && coerceNegHalf.Rounded == coerceNegInt.Rounded,
                "DiscreteInt negative half tie -16777215.5 matches -16777215");

            var reg = new EffectRegistry();
            reg.Register(JsonValue.Parse(
                "{\"name\":\"genA\",\"namespace\":\"synth\",\"func\":\"genA\"," +
                "\"globals\":{\"octaves\":{\"type\":\"int\",\"default\":2,\"min\":1,\"max\":8,\"uniform\":\"octaves\"}," +
                "\"loopOffset\":{\"type\":\"int\",\"default\":300,\"uniform\":\"loopOffset\"}}," +
                "\"textures\":{\"global_scratch\":{\"width\":\"screen\",\"height\":\"screen\"}}," +
                "\"passes\":[{\"name\":\"main\",\"program\":\"main\",\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}]}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"filtB\",\"namespace\":\"filter\",\"func\":\"filtB\"," +
                "\"globals\":{}," +
                "\"textures\":{\"global_scratch\":{\"width\":\"screen\",\"height\":\"screen\"}}," +
                "\"passes\":[{\"name\":\"main\",\"program\":\"main\",\"inputs\":{\"inputTex\":\"inputTex\",\"s\":\"global_scratch\"},\"outputs\":{\"fragColor\":\"outputTex\"}}]}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"coopW\",\"namespace\":\"filter\",\"func\":\"coopW\"," +
                "\"cooperatingGroups\":[{\"group\":\"accum\",\"role\":\"writer\",\"resources\":{\"global_buf\":\"write\"}}]," +
                "\"globals\":{}," +
                "\"textures\":{\"global_buf\":{\"width\":\"screen\",\"height\":\"screen\"}}," +
                "\"outputTex\":\"inputTex\"," +
                "\"passes\":[{\"name\":\"main\",\"program\":\"main\",\"inputs\":{\"inputTex\":\"inputTex\"},\"outputs\":{\"fragColor\":\"global_buf\"}}]}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"coopR\",\"namespace\":\"filter\",\"func\":\"coopR\"," +
                "\"cooperatingGroups\":[{\"group\":\"accum\",\"role\":\"reader\",\"resources\":{\"global_buf\":\"read\"}}]," +
                "\"globals\":{}," +
                "\"passes\":[{\"name\":\"main\",\"program\":\"main\",\"inputs\":{\"inputTex\":\"inputTex\",\"buf\":\"global_buf\"},\"outputs\":{\"fragColor\":\"outputTex\"}}]}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"emit2x\",\"namespace\":\"render\",\"func\":\"emit2x\"," +
                "\"cooperatingGroups\":[{\"group\":\"particles\",\"role\":\"owner\",\"resources\":{\"global_xyz\":\"write\"}}]," +
                "\"globals\":{\"heightTex\":{\"type\":\"surface\",\"default\":\"none\",\"colorModeUniform\":\"fieldActive\"}," +
                "\"diffuseTex\":{\"type\":\"surface\",\"default\":\"none\",\"colorModeUniform\":\"diffuseActive\"}}," +
                "\"textures\":{\"global_xyz\":{\"width\":64,\"height\":64}}," +
                "\"outputXyz\":\"global_xyz\"," +
                "\"passes\":[{\"name\":\"emit\",\"program\":\"emit\",\"inputs\":{\"h\":\"heightTex\",\"d\":\"diffuseTex\"},\"outputs\":{\"fragColor\":\"global_xyz\"}}]}"));
            reg.Register(JsonValue.Parse(
                "{\"name\":\"behA\",\"namespace\":\"points\",\"func\":\"behA\"," +
                "\"cooperatingGroups\":[{\"group\":\"particles\",\"role\":\"participant\",\"resources\":{\"global_xyz\":\"read-write\"}}]," +
                "\"globals\":{\"heightTex\":{\"type\":\"surface\",\"default\":\"none\",\"colorModeUniform\":\"fieldActive\"}," +
                "\"diffuseTex\":{\"type\":\"surface\",\"default\":\"none\",\"colorModeUniform\":\"diffuseActive\"}}," +
                "\"outputXyz\":\"inputXyz\"," +
                "\"passes\":[{\"name\":\"step\",\"program\":\"step\",\"inputs\":{\"xyz\":\"inputXyz\",\"heightTex\":\"heightTex\",\"diffuseTex\":\"diffuseTex\"},\"outputs\":{\"fragColor\":\"outputTex\"}}]}"));

            // Validator discrete int checks
            var vRoundOk = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\ngenA(octaves: 8.4).write(o0)\nrender(o0)"), reg), reg);
            Check(vRoundOk.Diagnostics.Count == 0 && vRoundOk.Plans[0].Chain[0].Args.Get("octaves").Number == 8.0, "int round-before-clamp 8.4 -> 8");
            var vRoundClamp = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\ngenA(octaves: 8.6).write(o0)\nrender(o0)"), reg), reg);
            Check(vRoundClamp.Diagnostics.Count == 1 && vRoundClamp.Diagnostics[0].Code == "S002" && vRoundClamp.Plans[0].Chain[0].Args.Get("octaves").Number == 8.0, "int 8.6 -> 9 clamped to 8 with S002");
            var vS016 = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\ngenA(loopOffset: 16777216).write(o0)\nrender(o0)"), reg), reg);
            Check(vS016.Diagnostics.Count == 1 && vS016.Diagnostics[0].Code == "S016" && vS016.Plans[0].Chain[0].Args.Get("loopOffset").Number == 300.0, "int 2^24 emits S016");
            var vNegHalfUnbounded = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\ngenA(loopOffset: -16777215.5).write(o0)\nrender(o0)"), reg), reg);
            var vNegIntUnbounded = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\ngenA(loopOffset: -16777215).write(o0)\nrender(o0)"), reg), reg);
            Check(vNegHalfUnbounded.Diagnostics.Count == 0 && vNegIntUnbounded.Diagnostics.Count == 0
                && vNegHalfUnbounded.Plans[0].Chain[0].Args.Get("loopOffset").Number == vNegIntUnbounded.Plans[0].Chain[0].Args.Get("loopOffset").Number
                && vNegHalfUnbounded.Plans[0].Chain[0].Args.Get("loopOffset").Number == -16777215.0,
                "int negative half tie -16777215.5 matches -16777215 on unbounded control");

            // 3. shaders pragma (3 precisions + trailing comment + contextual + P014 failures + real bundled Legacy1xStore)
            foreach (string ver in new[] { "1", "1.0", "1.0.353" })
            {
                var p = Parser.Parse(Lexer.Lex("search synth\nshaders " + ver + " // pinned\ngenA().write(o0)\nrender(o0)"), reg);
                var v = Validator.Validate(p, reg);
                Check(p.Shaders != null && p.Shaders.Value == ver && v.Shaders == ver && v.Diagnostics.Count == 0, "shaders pragma " + ver);
            }
            var pCtx = Parser.Parse(Lexer.Lex("search synth\nlet shaders = 3\ngenA(octaves: shaders).write(o0)\nrender(o0)"), reg);
            Check(pCtx.Shaders == null, "contextual shaders variable");
            foreach (string bad in new[] {
                "shaders 1\nsearch synth\ngenA().write(o0)",
                "search synth\nshaders\n1\ngenA().write(o0)",
                "search synth\nshaders 2.0\ngenA().write(o0)",
                "search synth\nshaders 01\ngenA().write(o0)",
                "search synth\nshaders 1\nshaders 1.5\ngenA().write(o0)"
            })
            {
                string code = null;
                try { Parser.Parse(Lexer.Lex(bad), reg); }
                catch (DslSyntaxError ex) { code = ex.Diagnostic?.Code; }
                Check(code == "P014", "invalid shaders pragma rejected with P014: " + bad.Replace("\n", "\\n"));
            }
            DslSyntaxError badShadersEditionErr = null;
            try { Parser.Parse(Lexer.Lex("search synth\nshaders 99\ngenA().write(o0)"), reg); }
            catch (DslSyntaxError ex) { badShadersEditionErr = ex; }
            Check(badShadersEditionErr != null
                && badShadersEditionErr.Diagnostic != null
                && badShadersEditionErr.Diagnostic.Code == "P014"
                && badShadersEditionErr.Diagnostic.Line == 2
                && badShadersEditionErr.Diagnostic.Column == 9
                && badShadersEditionErr.Diagnostic.Location != null
                && badShadersEditionErr.Diagnostic.Location.Line == 2
                && badShadersEditionErr.Diagnostic.Location.Column == 9,
                "unsupported shaders 99 reports P014 at version token line 2 column 9");

            // Real immutable Legacy1xStore editions (isolated from rolling Effects/)
            string bundledEffectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
            var bundledReg = EffectRegistry.LoadFromDirectory(bundledEffectsDir);
            var vNoisePosBoundary = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\nnoise(octaves: 16777215.5).write(o0)\nrender(o0)"), bundledReg), bundledReg);
            Check(vNoisePosBoundary.Diagnostics.Count == 1
                && vNoisePosBoundary.Diagnostics[0].Code == "S016"
                && !vNoisePosBoundary.Diagnostics.Exists(d => d.Code == "S002")
                && vNoisePosBoundary.Plans[0].Chain[0].Args.Get("octaves").Number == 2.0,
                "noise(octaves: 16777215.5) emits S016 before clamp");
            var vNoiseNegHalf = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\nnoise(octaves: -16777215.5).write(o0)\nrender(o0)"), bundledReg), bundledReg);
            var vNoiseNegInt = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\nnoise(octaves: -16777215).write(o0)\nrender(o0)"), bundledReg), bundledReg);
            Check(vNoiseNegHalf.Diagnostics.Count == 1 && vNoiseNegHalf.Diagnostics[0].Code == "S002"
                && vNoiseNegInt.Diagnostics.Count == 1 && vNoiseNegInt.Diagnostics[0].Code == "S002"
                && vNoiseNegHalf.Plans[0].Chain[0].Args.Get("octaves").Number == vNoiseNegInt.Plans[0].Chain[0].Args.Get("octaves").Number
                && vNoiseNegHalf.Plans[0].Chain[0].Args.Get("octaves").Number == 1.0,
                "noise(octaves: -16777215.5) matches -16777215 without S016");
            var legacyStore = Legacy1xStore.TryLoadForEffectsDirectory(bundledEffectsDir);
            Check(legacyStore != null, "bundled Legacy1xStore loads from package Legacy1x/");
            if (legacyStore != null)
            {
                var ed1 = legacyStore.ResolveEdition("1");
                var ed10 = legacyStore.ResolveEdition("1.0");
                var ed10353 = legacyStore.ResolveEdition("1.0.353");
                Check(ed1.Version == "1.5.48" && ed10.Version == "1.0.359" && ed10353.Version == "1.0.353",
                    "Legacy1xStore maps 1 -> 1.5.48, 1.0 -> 1.0.359, 1.0.353 -> 1.0.353");
                Check(ed1.Revision != ed10.Revision && ed10.Revision != ed10353.Revision,
                    "Legacy1xStore editions carry distinct git revisions");
                Check(ed1.ContentDigest != ed10.ContentDigest && ed10.ContentDigest != ed10353.ContentDigest,
                    "Legacy1xStore editions carry distinct content digests");
                Check(ed10.Shaders["render/renderLandscape3d:landscape.glsl"] != ed10353.Shaders["render/renderLandscape3d:landscape.glsl"],
                    "Legacy1xStore bundles distinct authentic 1.x shader sources per edition");

                var compiled1 = DslCompiler.Compile("search synth, synth3d, render\nshaders 1\nnoise(seed: 1).write(o1)\nheightmap3d(heightTex: read(o1)).renderLandscape3d().write(o0)\nrender(o0)", bundledReg);
                var compiled10 = DslCompiler.Compile("search synth, synth3d, render\nshaders 1.0\nnoise(seed: 1).write(o1)\nheightmap3d(heightTex: read(o1)).renderLandscape3d().write(o0)\nrender(o0)", bundledReg);
                var compiled10353 = DslCompiler.Compile("search synth, synth3d, render\nshaders 1.0.353\nnoise(seed: 1).write(o1)\nheightmap3d(heightTex: read(o1)).renderLandscape3d().write(o0)\nrender(o0)", bundledReg);
                Check(compiled1.Shaders == "1" && compiled1.ShadersEdition == "1.5.48" && compiled1.IsLegacy1x, "DslCompiler records shaders=1 and shadersEdition=1.5.48 on RenderGraph");
                Check(compiled10.Shaders == "1.0" && compiled10.ShadersEdition == "1.0.359" && compiled10.IsLegacy1x, "DslCompiler records shaders=1.0 and shadersEdition=1.0.359 on RenderGraph");
                Check(compiled10353.Shaders == "1.0.353" && compiled10353.ShadersEdition == "1.0.353" && compiled10353.IsLegacy1x, "DslCompiler records shaders=1.0.353 and shadersEdition=1.0.353 on RenderGraph");
                var reloaded = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(compiled10));
                Check(reloaded.Shaders == "1.0" && reloaded.ShadersEdition == "1.0.359" && reloaded.IsLegacy1x, "GraphLoader round-trips graph.shaders and graph.shadersEdition");

                // Edition-aware native Unity shader asset selection & cache identity (never falls back to rolling)
                var landscapePass1 = compiled1.Passes.Find(p => p.Func == "renderLandscape3d");
                var landscapePass10 = compiled10.Passes.Find(p => p.Func == "renderLandscape3d");
                var landscapePass353 = compiled10353.Passes.Find(p => p.Func == "renderLandscape3d");
                var hmPass10 = compiled10.Passes.Find(p => p.Func == "heightmap3d");
                var hmPass353 = compiled10353.Passes.Find(p => p.Func == "heightmap3d");
                string sh1 = Legacy1xStore.ShaderNameForPass(landscapePass1, ed1, ed1.Version);
                string sh10 = Legacy1xStore.ShaderNameForPass(landscapePass10, ed10, ed10.Version);
                string sh353 = Legacy1xStore.ShaderNameForPass(landscapePass353, ed10353, ed10353.Version);
                string sh2x = Legacy1xStore.ShaderNameForPass(landscapePass10, null, null);
                Check(sh1 == "Noisemaker/Legacy1x/1.5.48/render/renderLandscape3d", "1.5.48 resolves dedicated native HLSL asset for renderLandscape3d");
                Check(sh10 == "Noisemaker/Legacy1x/common/render/renderLandscape3d", "1.0.359 resolves frozen common native HLSL asset for renderLandscape3d");
                Check(sh353 == "Noisemaker/Legacy1x/1.0.353/render/renderLandscape3d", "1.0.353 resolves dedicated native HLSL asset for renderLandscape3d");
                Check(sh2x == "Noisemaker/render/renderLandscape3d" && sh2x != sh1 && sh2x != sh10 && sh2x != sh353,
                    "2.x rolling shader name is isolated from all 1.x native shader assets");
                Check(Legacy1xStore.ShaderNameForPass(hmPass10, ed10, ed10.Version) != Legacy1xStore.ShaderNameForPass(hmPass353, ed10353, ed10353.Version),
                    "1.0.359 and 1.0.353 resolve distinct native HLSL assets for heightmap3d");
                Check(Legacy1xStore.ShaderCacheKey(landscapePass1, ed1, ed1.Version) != Legacy1xStore.ShaderCacheKey(landscapePass10, ed10, ed10.Version)
                    && Legacy1xStore.ShaderCacheKey(landscapePass10, ed10, ed10.Version) != Legacy1xStore.ShaderCacheKey(landscapePass353, ed10353, ed10353.Version)
                    && Legacy1xStore.ShaderCacheKey(landscapePass10, ed10, ed10.Version) != Legacy1xStore.ShaderCacheKey(landscapePass10, null, null),
                    "Shader cache keys are edition-qualified and never alias across editions");

                // Fail closed when edition supply or native asset is missing
                bool rejectedUnbundled = false;
                try { DslCompiler.Compile("search synth\nshaders 1.0.999\nsolid().write(o0)\nrender(o0)", bundledReg); }
                catch (CompileException ex) { rejectedUnbundled = ex.Message == "ERR_UNSUPPORTED_SHADERS_EDITION"; }
                Check(rejectedUnbundled, "unbundled shaders 1.0.999 fails closed in DslCompiler.Compile");

                bool rejectedNoStore = false;
                try { DslCompiler.Compile("search synth\nshaders 1\ngenA().write(o0)\nrender(o0)", reg); }
                catch (CompileException ex) { rejectedNoStore = ex.Message == "ERR_UNSUPPORTED_SHADERS_EDITION"; }
                Check(rejectedNoStore, "in-memory EffectRegistry without Legacy1xStore fails closed on shaders 1 instead of using rolling reg");

                bool rejectedNullEdition = false;
                try { Legacy1xStore.ShaderNameForPass(landscapePass10, null, "1.0.359"); }
                catch (InvalidOperationException ex) { rejectedNullEdition = ex.Message.Contains("ERR_UNSUPPORTED_SHADERS_EDITION"); }
                Check(rejectedNullEdition, "ShaderNameForPass fails closed when shadersEdition is set without resolved Legacy1xEdition");

                bool rejectedMissingAsset = false;
                try { Legacy1xStore.ShaderNameForPass(new Pass { PassType = PassType.Effect, Namespace = "synth", Func = "notIn1x" }, ed10, ed10.Version); }
                catch (InvalidOperationException ex) { rejectedMissingAsset = ex.Message.Contains("ERR_MISSING_LEGACY_SHADER"); }
                Check(rejectedMissingAsset, "ShaderNameForPass fails closed when legacy edition lacks a native shader asset");
            }

            // 4. _id: validation, duplicates (S010 warning + compiles with positional fallback), let reuse (S011), value-position read(_id:) (S001), keying
            string dupIdDsl = "search synth, filter\ngenA(_id: \"a1\").filtB(_id: \"a1\").write(o0, _id: \"w0\")\nread(o0, _id: \"r0\").write(o1)\nrender(o1)";
            var vId = Validator.Validate(Parser.Parse(Lexer.Lex(dupIdDsl), reg), reg);
            Check(vId.Diagnostics.Count == 1 && vId.Diagnostics[0].Code == "S010" && vId.Diagnostics[0].Severity == DiagnosticSeverity.Warning,
                "duplicate _id emits S010 warning");
            Check(!vId.Plans[0].Chain[0].IdDuplicate && vId.Plans[0].Chain[1].IdDuplicate, "first keeps _id, second marked IdDuplicate");
            var compiledDupId = DslCompiler.Compile(dupIdDsl, reg);
            string expectedKey = Expander.ElementStateKey("a1", "synth.genA");
            Check(compiledDupId.Textures.ContainsKey("global_scratch_" + expectedKey), "_id keys private global texture through DslCompiler.Compile");
            Check(compiledDupId.Passes[0].StateId == expectedKey && !compiledDupId.Passes[0].Uniforms.ContainsKey("_id"), "StateId set and _id excluded from uniforms");
            Check(compiledDupId.Passes[1].StateId == null, "duplicate _id falls back to positional keying through DslCompiler.Compile");

            var vLetId = Validator.Validate(Parser.Parse(Lexer.Lex("search synth\nlet k = \"badVar\"\ngenA(_id: k).write(o0)\nrender(o0)"), reg), reg);
            Check(vLetId.Diagnostics.Count > 0 && vLetId.Diagnostics[0].Code == "S001", "variable-sourced _id emits S001");
            var vValReadId = Validator.Validate(Parser.Parse(Lexer.Lex("search synth, render\ngenA().write(o1)\nemit2x(heightTex: read(o1, _id: \"nope\")).write(o0)\nrender(o0)"), reg), reg);
            Check(vValReadId.Diagnostics.Exists(d => d.Code == "S001"), "value-position read(_id:) emits S001");

            // GraphPreflight recognizes volumeSize_id_*
            var idVolGraph = new RenderGraph();
            var idVolPass = new Pass { Id = "p0", PassName = "p0" };
            idVolPass.Uniforms.Add("volumeSize_id_v1@synth3d.noise3d", UniformValue.Of(128.0));
            idVolGraph.Passes.Add(idVolPass);
            var pfRep = GraphPreflight.Preflight(idVolGraph, 4096, 0);
            Check(pfRep.Clamps.Count == 1 && pfRep.Clamps[0].Field == "volumeSize_id_v1@synth3d.noise3d", "GraphPreflight clamps volumeSize_id_*");

            // 5. cooperatingGroups + private-global isolation (2.x vs shaders 1)
            var g2 = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search synth, filter\ngenA().filtB().write(o0)\nrender(o0)"), reg), reg), reg);
            Check(g2.Passes[1].Inputs["s"] == "global_scratch_chain_0_node_1", "2.x isolates undeclared global_scratch across distinct effects");
            var g1 = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search synth, filter\nshaders 1\ngenA().filtB().write(o0)\nrender(o0)"), reg), reg), reg);
            Check(g1.Passes[1].Inputs["s"] == "global_scratch_chain_0", "shaders 1 shares global_scratch across distinct effects");
            var gc = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search synth, filter\ngenA().coopW(_id: \"w1\").coopR().write(o0)\nrender(o0)"), reg), reg), reg);
            string expectedBuf = "global_buf_" + Expander.ElementStateKey("w1", "filter.coopW");
            Check(gc.Passes[1].Outputs["fragColor"] == expectedBuf && gc.Passes[2].Inputs["buf"] == expectedBuf, "cooperatingGroups shares under owner _id");

            // 6. Inline starters + shaders 1 rejection
            var vInline = Validator.Validate(Parser.Parse(Lexer.Lex("search synth, render\ngenA().emit2x().write(o0)\nrender(o0)"), reg), reg);
            Check(!vInline.Diagnostics.Exists(d => d.Code == "S005") && vInline.Plans[0].Chain[1].InlineStarter, "2.x allows inline starter");
            var eInline = Expander.Expand(vInline, reg);
            Check(eInline.Passes[1].Inputs["h"] == "node_0_out" && eInline.Passes[1].Uniforms["fieldActive"].Number == 1.0, "inline starter binds upstream 2D to first unset surface");
            var vInline1 = Validator.Validate(Parser.Parse(Lexer.Lex("search synth, render\nshaders 1\ngenA().emit2x().write(o0)\nrender(o0)"), reg), reg);
            Check(vInline1.Diagnostics.Exists(d => d.Code == "S005"), "shaders 1 rejects inline starter with S005");

            // 7. Particle emitter surface forwarding + override isolation (no leak)
            var ePart = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex(
                "search synth, render, points\ngenA().write(o1)\ngenA().write(o2)\n" +
                "emit2x(heightTex: o1, diffuseTex: o2).behA().behA(heightTex: none).behA().write(o0)\nrender(o0)"), reg), reg), reg);
            var behPasses = ePart.Passes.FindAll(p => p.Func == "behA");
            Check(behPasses.Count == 3, "three behavior passes");
            Check(behPasses[0].Inputs["heightTex"] == "global_o1" && behPasses[0].Uniforms["fieldActive"].Number == 1.0, "behA[0] inherits heightTex");
            Check(behPasses[1].Inputs["heightTex"] == "none" && behPasses[1].Uniforms["fieldActive"].Number == 0.0, "behA[1] overrides heightTex: none");
            Check(behPasses[2].Inputs["heightTex"] == "global_o1" && behPasses[2].Uniforms["fieldActive"].Number == 1.0, "behA[2] still inherits heightTex without leak");

            // 8. Portable Effect v2 admission + object-keyed passes + legacy version tolerance + fail-closed checks
            var regP = new EffectRegistry();
            regP.Register(JsonValue.Parse(
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"name\":\"p2\",\"namespace\":\"synth\",\"func\":\"p2\"," +
                "\"globals\":{},\"passes\":{\"main\":{\"program\":\"main\",\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"}}}}"));
            var p2 = regP.GetEffect("synth.p2");
            Check(p2 != null && p2.Passes.Kind == JsonKind.Array && p2.Passes.AsArray.Count == 1 && p2.Passes.AsArray[0].Get("name").AsString == "main",
                "Portable Effect v2 object-keyed passes normalized");
            regP.Register(JsonValue.Parse(
                "{\"name\":\"legacyV9\",\"namespace\":\"synth\",\"func\":\"legacyV9\",\"version\":9,\"globals\":{},\"passes\":[]}"));
            Check(regP.GetEffect("synth.legacyV9") != null, "legacy definition without format ignores version field");
            bool rejectedV1 = false;
            try { regP.Register(JsonValue.Parse("{\"format\":\"noisemaker-portable-effect\",\"version\":1,\"name\":\"p1\",\"namespace\":\"synth\",\"func\":\"p1\",\"passes\":[]}")); }
            catch (InvalidOperationException) { rejectedV1 = true; }
            Check(rejectedV1, "Portable Effect v1 rejected fail-closed");
            bool rejectedV3 = false;
            try { regP.Register(JsonValue.Parse("{\"format\":\"noisemaker-portable-effect\",\"version\":3,\"name\":\"p3\",\"namespace\":\"synth\",\"func\":\"p3\",\"passes\":[]}")); }
            catch (InvalidOperationException) { rejectedV3 = true; }
            Check(rejectedV3, "Portable Effect v3 rejected fail-closed");

            // 9. uniformSpecs typing in every edition & edition-aware runtime automation int rounding
            var regU = new EffectRegistry();
            regU.Register(JsonValue.Parse(
                "{\"name\":\"intOsc\",\"namespace\":\"synth\",\"func\":\"intOsc\"," +
                "\"globals\":{\"speed\":{\"type\":\"int\",\"default\":1,\"min\":-5,\"max\":5,\"uniform\":\"speed\"}," +
                "\"mode\":{\"type\":\"int\",\"default\":0,\"uniform\":\"mode\",\"choices\":{\"a\":0,\"b\":1}}}," +
                "\"passes\":[{\"program\":\"main\",\"inputs\":{},\"outputs\":{\"fragColor\":\"outputTex\"},\"uniforms\":{\"aliasedSpeed\":\"speed\"}}]}"));
            var u2 = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search synth\nintOsc(speed: -1.5).write(o0)\nrender(o0)"), regU), regU), regU);
            Check(u2.Passes[0].Uniforms["speed"].Number == -1.0, "2.x int speed -1.5 rounds to -1");
            Check(u2.Passes[0].UniformSpecs["speed"].Type == "int", "2.x uniformSpecs.speed carries type int");
            Check(u2.Passes[0].UniformSpecs.ContainsKey("aliasedSpeed") && u2.Passes[0].UniformSpecs["aliasedSpeed"].Type == "int", "2.x uniformSpecs propagates int type onto pass-aliased uniforms");
            Check(u2.Passes[0].UniformSpecs.ContainsKey("mode") && u2.Passes[0].UniformSpecs["mode"].Type == "int", "2.x uniformSpecs includes int choices");
            var u1 = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search synth\nshaders 1\nintOsc(speed: 1).write(o0)\nrender(o0)"), regU), regU), regU);
            Check(u1.Passes[0].UniformSpecs["speed"].Type == "int", "shaders 1 preserves type int on uniformSpecs (runtime decides rounding)");
            Check(u1.Passes[0].UniformSpecs.ContainsKey("aliasedSpeed") && u1.Passes[0].UniformSpecs["aliasedSpeed"].Type == "int", "shaders 1 propagates pass-aliased int uniformSpecs");
            Check(u1.Passes[0].UniformSpecs.ContainsKey("mode") && u1.Passes[0].UniformSpecs["mode"].Type == "int", "shaders 1 preserves int choices in uniformSpecs");
            // Automation scaling: 2.x rounds int UniformSpec using Math.round semantics and refuses >= 2^24;
            // shaders 1 leaves non-LegacyRound int specs unrounded and rounds LegacyRound selectors.
            var oscNegHalf = JsonValue.Parse("{\"type\":\"Oscillator\",\"oscType\":0,\"min\":0.25,\"max\":0.25,\"speed\":0,\"offset\":0,\"seed\":1}");
            var oscPosHalf = JsonValue.Parse("{\"type\":\"Oscillator\",\"oscType\":0,\"min\":0.75,\"max\":0.75,\"speed\":0,\"offset\":0,\"seed\":1}");
            var intRange = new UniformSpec { Type = "int", HasRange = true, Min = -5, Max = 5 };
            Check(Automation.Evaluate(oscNegHalf, 0.0, intRange) == -2.0, "Automation 2.x int spec rounds -2.5 to -2");
            Check(Automation.Evaluate(oscPosHalf, 0.0, intRange) == 3.0, "Automation 2.x int spec rounds 2.5 to 3");
            Check(Math.Abs(Automation.Evaluate(oscPosHalf, 0.0, u1.Passes[0].UniformSpecs["speed"], legacy1x: true) - 2.5) < 1e-9,
                "shaders 1 non-LegacyRound int spec does not round fractional automation");
            var legacyRoundSpec = new UniformSpec { Type = "int", LegacyRound = true, HasRange = true, Min = -5, Max = 5 };
            Check(Automation.Evaluate(oscPosHalf, 0.0, legacyRoundSpec, legacy1x: true) == 3.0,
                "shaders 1 LegacyRound int spec rounds fractional automation");
            bool threwHugeInt = false;
            try
            {
                var hugeSpec = new UniformSpec { Type = "int", HasRange = true, Min = 16777216, Max = 16777216 };
                Automation.Evaluate(oscPosHalf, 0.0, hugeSpec, legacy1x: false);
            }
            catch (ArgumentOutOfRangeException) { threwHugeInt = true; }
            Check(threwHugeInt, "Automation 2.x int spec refuses |round(x)| >= 2^24");

            // 11. _id_-keyed volumeSize scoping and write3d/read3d handoff
            var regVol = new EffectRegistry();
            regVol.Register(JsonValue.Parse(
                "{\"name\":\"volGen\",\"namespace\":\"synth3d\",\"func\":\"volGen\"," +
                "\"textures\":{\"volumeCache\":{\"width\":{\"param\":\"volumeSize\",\"default\":64},\"height\":{\"param\":\"volumeSize\",\"power\":2,\"default\":4096},\"format\":\"rgba16f\"}}," +
                "\"globals\":{\"volumeSize\":{\"type\":\"int\",\"default\":64,\"uniform\":\"volumeSize\"}}," +
                "\"outputTex3d\":\"volumeCache\"," +
                "\"passes\":[{\"program\":\"main\",\"inputs\":{},\"outputs\":{\"fragColor\":\"volumeCache\"},\"viewport\":{\"width\":{\"param\":\"volumeSize\",\"default\":64},\"height\":{\"param\":\"volumeSize\",\"power\":2,\"default\":4096}}}]}"));
            regVol.Register(JsonValue.Parse(
                "{\"name\":\"volView\",\"namespace\":\"render\",\"func\":\"volView\"," +
                "\"globals\":{\"volumeSize\":{\"type\":\"int\",\"default\":64,\"uniform\":\"volumeSize\"}}," +
                "\"passes\":[{\"program\":\"main\",\"inputs\":{\"volumeCache\":\"inputTex3d\"},\"outputs\":{\"fragColor\":\"outputTex\"}}]}"));
            var volRes = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex(
                "search synth3d, render\n" +
                "volGen(_id: \"volA\", volumeSize: 32).write3d(vol0, none)\n" +
                "read3d(vol0, none).volView().write(o0)\n" +
                "render(o0)"), regVol), regVol), regVol);
            const string expectedVolKey = "volumeSize_id_volA@synth3d.volGen";
            Check(volRes.TextureSpecs["id_volA@synth3d.volGen_volumeCache"].Width.Param == expectedVolKey, "_id_ keyed volume texture width uses volumeSize_<stateKey>");
            Check(volRes.TextureSpecs["global_vol0"].Width.Param == expectedVolKey, "write3d exported global_vol0 preserves _id_ volumeSize param");
            Check(volRes.Passes[0].ViewportWidth.Param == expectedVolKey, "_id_ keyed volume viewport uses volumeSize_<stateKey>");
            Pass viewPass = volRes.Passes.Find(p => p.EffectKey == "render.volView");
            Check(viewPass != null && viewPass.Uniforms.ContainsKey(expectedVolKey) && viewPass.Uniforms[expectedVolKey].Number == 32.0, "read3d hands off _id_ volumeSize param and value");
            Check(viewPass != null && viewPass.Uniforms.ContainsKey("volumeSize") && viewPass.Uniforms["volumeSize"].Number == 32.0, "read3d hands off numeric volumeSize=32");
            // Forward-referenced read3d (before write3d) resolves the producer's _id_ volumeSize too.
            var volFwd = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex(
                "search synth3d, render\n" +
                "read3d(vol0, none).volView().write(o0)\n" +
                "volGen(_id: \"volA\", volumeSize: 32).write3d(vol0, none)\n" +
                "render(o0)"), regVol), regVol), regVol);
            Pass fwdViewPass = volFwd.Passes.Find(p => p.EffectKey == "render.volView");
            Check(fwdViewPass != null && fwdViewPass.Uniforms.ContainsKey(expectedVolKey) && fwdViewPass.Uniforms[expectedVolKey].Number == 32.0, "forward-referenced read3d resolves _id_ volumeSize param and value");

            var regSt = new EffectRegistry();
            regSt.Register(JsonValue.Parse(
                "{\"name\":\"emitSt\",\"namespace\":\"render\",\"func\":\"emitSt\"," +
                "\"cooperatingGroups\":[{\"group\":\"particles\",\"role\":\"owner\",\"resources\":{\"global_xyz\":{\"kind\":\"texture\",\"role\":\"owner\"}}}]," +
                "\"textures\":{\"global_xyz\":{\"width\":{\"param\":\"stateSize\",\"default\":256},\"height\":{\"param\":\"stateSize\",\"default\":256},\"format\":\"rgba32f\"}}," +
                "\"globals\":{\"stateSize\":{\"type\":\"int\",\"default\":256,\"uniform\":\"stateSize\"}}," +
                "\"passes\":[{\"program\":\"emit\",\"inputs\":{},\"outputs\":{\"color\":\"global_xyz\"}}]}"));
            regSt.Register(JsonValue.Parse(
                "{\"name\":\"behSt\",\"namespace\":\"points\",\"func\":\"behSt\"," +
                "\"cooperatingGroups\":[{\"group\":\"particles\",\"role\":\"member\",\"resources\":{\"global_xyz\":{\"kind\":\"texture\",\"role\":\"reader\"}}}]," +
                "\"textures\":{\"global_zState\":{\"width\":{\"param\":\"stateSize\",\"default\":512},\"height\":{\"param\":\"stateSize\",\"default\":512},\"format\":\"rgba32f\"}}," +
                "\"globals\":{\"stateSize\":{\"type\":\"int\",\"default\":512,\"uniform\":\"stateSize\"}}," +
                "\"passes\":[{\"program\":\"step\",\"inputs\":{\"xyzTex\":\"global_xyz\"},\"outputs\":{\"color\":\"global_zState\"}}]}"));
            var st2 = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search render, points\nemitSt(stateSize: 64).behSt().emitSt().behSt().write(o0)\nrender(o0)"), regSt), regSt), regSt);
            Check(!st2.Passes[0].InheritsStateSize && st2.Passes[0].Uniforms["stateSize"].Number == 64.0, "2.x first emitter owns stateSize=64");
            Check(st2.Passes[1].InheritsStateSize && st2.Passes[1].Uniforms["stateSize"].Number == 64.0 && st2.Passes[1].Uniforms["stateSize_node_0"].Number == 64.0, "2.x downstream behavior inherits stateSize=64");
            Check(!st2.Passes[2].InheritsStateSize && st2.Passes[2].Uniforms["stateSize"].Number == 256.0, "2.x second emitter resets own stateSize default=256");
            Check(st2.Passes[3].InheritsStateSize && st2.Passes[3].Uniforms["stateSize"].Number == 256.0, "2.x second behavior inherits 256");
            var st1 = Expander.Expand(Validator.Validate(Parser.Parse(Lexer.Lex("search render, points\nshaders 1\nemitSt(stateSize: 64).behSt().write(o0)\nrender(o0)"), regSt), regSt), regSt);
            Check(st1.Passes[1].InheritsStateSize && st1.Passes[1].Uniforms["stateSize"].Number == 64.0, "shaders 1 downstream behavior inherits stateSize=64 like 2.x");

            // 12. Caller user.* Portable overlay onto isolated legacy 1.x editions (non-mutating),
            //     tiling/loopLevel validation, and 2.x multi-instance flow()/pointsRender() isolation (driven by noise()).
            {
            string effectsDir = Path.Combine(Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects");
            if (!Directory.Exists(effectsDir))
                effectsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "unity", "com.noisemaker.hlsl", "Effects"));
            var baseBundledReg = EffectRegistry.LoadFromDirectory(effectsDir);
            var bundledLegacyStore = Legacy1xStore.TryLoadForEffectsDirectory(effectsDir);
            Check(bundledLegacyStore != null, "bundled Legacy1xStore loaded for user overlay & particle isolation tests");

            // Authoritative tiling ('exact'|'overlap'|'none') with tiling-spec contract and loopLevel ('noise'|'exact') admitted;
            // invalid tiling/samplingRadius/tilingReason/loopLevel combinations rejected fail-closed.
            foreach (string validDef in new[]
            {
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"exact\"}",
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"exact\",\"samplingRadius\":0}",
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"samplingRadius\":1}",
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"samplingRadius\":{\"px\":4,\"renderScale\":true}}",
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"globals\":{\"radius\":{\"type\":\"float\",\"default\":2}},\"samplingRadius\":{\"max\":[{\"param\":\"radius\",\"scale\":1.5,\"add\":1,\"min\":0,\"max\":16,\"abs\":true,\"renderScale\":true},{\"sum\":[{\"px\":2},{\"prod\":[{\"param\":\"radius\"},{\"px\":1}]}]}]}}",
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"none\",\"tilingReason\":\"reads frame history\"}"
            })
            {
                EffectRegistry.ValidatePortableEnvelope(JsonValue.Parse(validDef));
            }
            foreach (string validLoop in new[] { "noise", "exact" })
            {
                EffectRegistry.ValidatePortableEnvelope(JsonValue.Parse(
                    "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"loopLevel\":\"" + validLoop + "\"}"));
            }
            foreach (var badCase in new[]
            {
                ("tiling seamless", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"seamless\"}"),
                ("tiling approximate", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"approximate\"}"),
                ("overlap missing samplingRadius", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"loopLevel\":\"noise\"}"),
                ("overlap with tilingReason", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"samplingRadius\":1,\"tilingReason\":\"not allowed\"}"),
                ("overlap negative samplingRadius", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"samplingRadius\":-1}"),
                ("overlap empty samplingRadius object", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"samplingRadius\":{}}"),
                ("overlap mixed px and param", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"globals\":{\"r\":{\"type\":\"float\",\"default\":1}},\"samplingRadius\":{\"px\":2,\"param\":\"r\"}}"),
                ("overlap unknown param", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"globals\":{\"r\":{\"type\":\"float\",\"default\":1}},\"samplingRadius\":{\"param\":\"missing\"}}"),
                ("overlap min exceeds max", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"globals\":{\"r\":{\"type\":\"float\",\"default\":1}},\"samplingRadius\":{\"param\":\"r\",\"min\":5,\"max\":2}}"),
                ("overlap empty combine array", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"overlap\",\"samplingRadius\":{\"max\":[]}}"),
                ("exact non-zero samplingRadius", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"exact\",\"samplingRadius\":2}"),
                ("exact with tilingReason", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"exact\",\"tilingReason\":\"nope\"}"),
                ("none missing tilingReason", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"none\"}"),
                ("none with samplingRadius", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"tiling\":\"none\",\"tilingReason\":\"stateful\",\"samplingRadius\":1}"),
                ("samplingRadius without tiling", "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"samplingRadius\":1}")
            })
            {
                bool threwBadTiling = false;
                try
                {
                    EffectRegistry.ValidatePortableEnvelope(JsonValue.Parse(badCase.Item2));
                }
                catch (InvalidOperationException) { threwBadTiling = true; }
                Check(threwBadTiling, badCase.Item1 + " rejected by ValidatePortableEnvelope");
            }
            foreach (string badLoop in new[] { "periodic", "approximate", "none" })
            {
                bool threwBadLoop = false;
                try
                {
                    EffectRegistry.ValidatePortableEnvelope(JsonValue.Parse(
                        "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"loopLevel\":\"" + badLoop + "\"}"));
                }
                catch (InvalidOperationException) { threwBadLoop = true; }
                Check(threwBadLoop, "invalid loopLevel '" + badLoop + "' rejected by ValidatePortableEnvelope");
            }

            // Caller-registered user.* Portable v2 effect compiles under all three legacy pragma precisions
            var callerReg = EffectRegistry.LoadFromDirectory(effectsDir);
            callerReg.Register(JsonValue.Parse(
                "{\"format\":\"noisemaker-portable-effect\",\"version\":2,\"name\":\"CustomTint\",\"namespace\":\"user\",\"func\":\"customTint\"," +
                "\"tiling\":\"exact\",\"loopLevel\":\"exact\"," +
                "\"globals\":{\"mode\":{\"type\":\"int\",\"default\":0,\"choices\":{\"warm\":0,\"cool\":1},\"uniform\":\"mode\"}}," +
                "\"passes\":[{\"name\":\"tint\",\"program\":\"tint\",\"inputs\":{\"inputTex\":\"inputTex\"},\"outputs\":{\"fragColor\":\"outputTex\"}}]}"));
            foreach (var tc in new[] { ("1", "1.5.48"), ("1.0", "1.0.359"), ("1.0.353", "1.0.353") })
            {
                RenderGraph lg = DslCompiler.Compile(
                    "search synth, user\nshaders " + tc.Item1 + "\nnoise().customTint(mode: cool).write(o0)\nrender(o0)\n",
                    callerReg, null, bundledLegacyStore);
                Check(lg.IsLegacy1x && lg.ShadersEdition == tc.Item2, "user.* compiles under shaders " + tc.Item1);
                Pass userPass = lg.Passes.Find(p => p.Namespace == "user" && p.Func == "customTint");
                Check(userPass != null, "legacy graph retains overlaid user.customTint pass for shaders " + tc.Item1);
                Legacy1xEdition ed = bundledLegacyStore.ResolveEdition(tc.Item1);
                Check(ed.Registry.GetEffect("user.customTint") == null, "cached legacy edition registry is never mutated by user.* overlay (" + tc.Item1 + ")");
                if (userPass != null)
                    Check(Legacy1xStore.ShaderNameForPass(userPass, ed, tc.Item2) == "Noisemaker/user/customTint",
                        "Legacy1xStore.ShaderNameForPass routes user.* outside Legacy1x (" + tc.Item1 + ")");
            }
            Check(baseBundledReg.GetEffect("user.customTint") == null, "base bundled registry is never mutated by user.* overlay");

            // Multi-instance flow() driven by noise() + multi-instance pointsRender() isolate private globals in 2.x while sharing global_xyz
            RenderGraph p2x = DslCompiler.Compile(
                "search synth, points, render\nnoise().pointsEmit().flow().flow().pointsRender().pointsRender().write(o0)\nrender(o0)\n",
                baseBundledReg);
            var xyz2x = new HashSet<string>();
            var flowBase2x = new HashSet<string>();
            var trail2x = new HashSet<string>();
            foreach (Pass p in p2x.Passes)
            {
                foreach (string v in p.Inputs.Values)
                {
                    if (v != null && v.StartsWith("global_xyz_", StringComparison.Ordinal)) xyz2x.Add(v);
                    if (p.Func == "flow" && v != null && v.StartsWith("global_flow_base_color_", StringComparison.Ordinal)) flowBase2x.Add(v);
                    if (p.Func == "pointsRender" && v != null && v.StartsWith("global_points_trail_", StringComparison.Ordinal)) trail2x.Add(v);
                }
                foreach (string v in p.Outputs.Values)
                {
                    if (v != null && v.StartsWith("global_xyz_", StringComparison.Ordinal)) xyz2x.Add(v);
                    if (p.Func == "flow" && v != null && v.StartsWith("global_flow_base_color_", StringComparison.Ordinal)) flowBase2x.Add(v);
                    if (p.Func == "pointsRender" && v != null && v.StartsWith("global_points_trail_", StringComparison.Ordinal)) trail2x.Add(v);
                }
            }
            Check(xyz2x.Count == 1, "2.x particle chain shares global_xyz across emitter/flow/render");
            Check(flowBase2x.Count == 2, "2.x multi-instance flow() isolates global_flow_base_color per instance");
            Check(trail2x.Count == 2, "2.x multi-instance pointsRender() isolates global_points_trail per instance");

            // Under shaders 1, legacy particle sharing still shares global_flow_base_color
            RenderGraph p1x = DslCompiler.Compile(
                "search synth, points, render\nshaders 1\nnoise().pointsEmit().flow().flow().pointsRender().pointsRender().write(o0)\nrender(o0)\n",
                baseBundledReg, null, bundledLegacyStore);
            var flowBase1x = new HashSet<string>();
            foreach (Pass p in p1x.Passes)
                foreach (string v in p.Outputs.Values)
                    if (v != null && v.StartsWith("global_flow_base_color_", StringComparison.Ordinal)) flowBase1x.Add(v);
            Check(flowBase1x.Count == 1, "shaders 1 preserves legacy particle-pipeline sharing of global_flow_base_color");

            // 13. GAP-057: program camera and pass.viewport normalized JSON & GraphLoader round-trip.
            {
                // Absent camera: omitted from normalized JSON and loads as null.
                RenderGraph noCamLive = DslCompiler.Compile("search synth\nnoise().write(o0)\nrender(o0)\n", baseBundledReg);
                string noCamJson = DslCompiler.ToNormalizedJson(noCamLive);
                Check(noCamLive.Camera == null, "GAP-057 absent camera compiles to null");
                Check(!noCamJson.Contains("\"camera\":"), "GAP-057 absent camera omitted from normalized JSON");
                RenderGraph noCamLoaded = GraphLoader.FromJson(noCamJson);
                Check(noCamLoaded.Camera == null, "GAP-057 absent camera loads as null");

                // Bare camera(): source statement with defaults, round-trips cleanly.
                RenderGraph bareCamLive = DslCompiler.Compile("search synth\ncamera()\nnoise().write(o0)\nrender(o0)\n", baseBundledReg);
                string bareCamJson = DslCompiler.ToNormalizedJson(bareCamLive);
                Check(bareCamJson.Contains("\"camera\":{\"source\":\"statement\","), "GAP-057 bare camera() serialized with source=statement");
                RenderGraph bareCamLoaded = GraphLoader.FromJson(bareCamJson);
                Check(bareCamLoaded.Camera != null && bareCamLoaded.Camera.Pos[2] == 5.0 && bareCamLoaded.Camera.Fov == 60.0 && bareCamLoaded.Camera.Bound.Count == 0,
                    "GAP-057 bare camera() round-trips defaults");
                Check(DslCompiler.ToNormalizedJson(bareCamLoaded) == bareCamJson, "GAP-057 bare camera() re-serialization is byte-identical");

                // Literal camera(...): all 7 fields round-trip identically.
                RenderGraph litCamLive = DslCompiler.Compile(
                    "search synth\ncamera(pos: [1, 2, 3], target: [-1, 0.5, 0], up: [0, 0, 1], fov: 35, height: 4.5, near: 0.25, far: 250)\nnoise().write(o0)\nrender(o0)\n",
                    baseBundledReg);
                string litCamJson = DslCompiler.ToNormalizedJson(litCamLive);
                RenderGraph litCamLoaded = GraphLoader.FromJson(litCamJson);
                Check(litCamLoaded.Camera != null, "GAP-057 literal camera loaded");
                Check(litCamLoaded.Camera.Pos[0] == 1 && litCamLoaded.Camera.Pos[1] == 2 && litCamLoaded.Camera.Pos[2] == 3,
                    "GAP-057 literal camera pos round-trips");
                Check(litCamLoaded.Camera.Target[0] == -1 && litCamLoaded.Camera.Target[1] == 0.5 && litCamLoaded.Camera.Target[2] == 0,
                    "GAP-057 literal camera target round-trips");
                Check(litCamLoaded.Camera.Up[0] == 0 && litCamLoaded.Camera.Up[1] == 0 && litCamLoaded.Camera.Up[2] == 1,
                    "GAP-057 literal camera up round-trips");
                Check(litCamLoaded.Camera.Fov == 35 && litCamLoaded.Camera.Height == 4.5 &&
                      litCamLoaded.Camera.Near == 0.25 && litCamLoaded.Camera.Far == 250,
                    "GAP-057 literal camera scalar fields round-trip");
                Check(litCamLoaded.Camera.Bound.Count == 0, "GAP-057 literal camera has empty bound list");
                Check(DslCompiler.ToNormalizedJson(litCamLoaded) == litCamJson, "GAP-057 literal camera re-serialization is byte-identical");

                // Bound camera(...): osc(), midi(), audio() scalar and per-component vec3 bindings.
                RenderGraph boundCamLive = DslCompiler.Compile(
                    "search synth\n" +
                    "camera(pos: [osc(type: saw, min: 0.2, max: 0.8, speed: 2, offset: 0.25, seed: 3), 1, 5], " +
                    "fov: midi(2, mode: cc, cc: 7, min: 0.1, max: 0.9, sensitivity: 1.5, name: \"k\", id: \"i\"), " +
                    "height: audio(low, min: 0.2, max: 0.7, channel: 2, name: \"a\", id: \"b\"))\n" +
                    "noise().write(o0)\nrender(o0)\n",
                    baseBundledReg);
                string boundCamJson = DslCompiler.ToNormalizedJson(boundCamLive);
                int camIdx = boundCamJson.IndexOf("\"camera\":", StringComparison.Ordinal);
                Check(camIdx > 0, "GAP-057 bound camera emitted in normalized JSON");
                string camSlice = boundCamJson.Substring(camIdx);
                Check(!camSlice.Contains("\"_ast\"") && !camSlice.Contains("\"_varRef\"") && !camSlice.Contains("\"_invalid\""),
                    "GAP-057 camera JSON strips internal _ast/_varRef/_invalid:false metadata");
                Check(camSlice.Contains("\"bound\":[\"pos\",\"fov\",\"height\"]"),
                    "GAP-057 bound camera emits canonical bound field list");
                RenderGraph boundCamLoaded = GraphLoader.FromJson(boundCamJson);
                Check(boundCamLoaded.Camera != null, "GAP-057 bound camera loads");
                Check(boundCamLoaded.Camera.Pos[1] == 1 && boundCamLoaded.Camera.Pos[2] == 5,
                    "GAP-057 mixed vec3 camera preserves literal components");
                Check(boundCamLoaded.Camera.Bindings.ContainsKey("pos") &&
                      boundCamLoaded.Camera.Bindings["pos"][0] != null &&
                      boundCamLoaded.Camera.Bindings["pos"][0].Get("type").AsString == "Oscillator" &&
                      boundCamLoaded.Camera.Bindings["pos"][1] == null &&
                      boundCamLoaded.Camera.Bindings["pos"][2] == null,
                    "GAP-057 mixed vec3 camera restores per-component oscillator binding");
                Check(boundCamLoaded.Camera.Bindings.ContainsKey("fov") &&
                      boundCamLoaded.Camera.Bindings["fov"][0].Get("type").AsString == "Midi" &&
                      boundCamLoaded.Camera.Bindings["fov"][0].Get("cc").AsNumber == 7 &&
                      boundCamLoaded.Camera.Bindings["fov"][0].Get("name").AsString == "k",
                    "GAP-057 scalar camera restores midi binding");
                Check(boundCamLoaded.Camera.Bindings.ContainsKey("height") &&
                      boundCamLoaded.Camera.Bindings["height"][0].Get("type").AsString == "Audio" &&
                      boundCamLoaded.Camera.Bindings["height"][0].Get("channel").AsNumber == 2 &&
                      boundCamLoaded.Camera.Bindings["height"][0].Get("id").AsString == "b",
                    "GAP-057 scalar camera restores audio binding");
                var camPosRange = new UniformSpec { Min = -100, Max = 100 };
                var camFovRange = new UniformSpec { Min = 1, Max = 179 };
                var camHeightRange = new UniformSpec { Min = 0.01, Max = 100 };
                var midiState = new MidiState();
                midiState.HandleMessage(new byte[] { 0xb1, 7, 64 }, "i", "k");
                var audioState = new AudioState();
                audioState.RegisterDevice("b", "a", 2);
                audioState.SetChannelValues("b", 2, low: 0.6, mid: 0.3, high: 0.2, vol: 0.4);
                CheckApprox(
                    Automation.Evaluate(boundCamLoaded.Camera.Bindings["pos"][0], 0.35, camPosRange, midiState, audioState),
                    Automation.Evaluate(boundCamLive.Camera.Bindings["pos"][0], 0.35, camPosRange, midiState, audioState),
                    1e-12, "GAP-057 loaded oscillator camera binding evaluates identically to live");
                CheckApprox(
                    Automation.Evaluate(boundCamLoaded.Camera.Bindings["fov"][0], 0.35, camFovRange, midiState, audioState),
                    Automation.Evaluate(boundCamLive.Camera.Bindings["fov"][0], 0.35, camFovRange, midiState, audioState),
                    1e-12, "GAP-057 loaded midi camera binding evaluates identically to live");
                CheckApprox(
                    Automation.Evaluate(boundCamLoaded.Camera.Bindings["height"][0], 0.35, camHeightRange, midiState, audioState),
                    Automation.Evaluate(boundCamLive.Camera.Bindings["height"][0], 0.35, camHeightRange, midiState, audioState),
                    1e-12, "GAP-057 loaded audio camera binding evaluates identically to live");
                Check(DslCompiler.ToNormalizedJson(boundCamLoaded) == boundCamJson,
                    "GAP-057 bound camera re-serialization is byte-identical");

                // Malformed camera JSON fails closed with FormatException.
                foreach (var badCam in new[]
                {
                    ("non-object camera", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":123}"),
                    ("missing camera.fields", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"source\":\"statement\"}}"),
                    ("non-object camera.fields", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"fields\":[]}}"),
                    ("wrong-length camera.fields.pos", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"fields\":{\"pos\":[0,1]}}}"),
                    ("non-descriptor object in camera.fields.fov", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"fields\":{\"fov\":{\"type\":\"Bogus\"}}}}"),
                    ("string in camera.fields.pos", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"fields\":{\"pos\":[\"bad\",0,5]}}}"),
                    ("non-string camera.source", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"source\":42,\"fields\":{}}}"),
                    ("non-array camera.bound", "{\"id\":\"x\",\"passes\":[],\"allocations\":{},\"textures\":{},\"camera\":{\"fields\":{},\"bound\":\"pos\"}}")
                })
                {
                    bool threwBadCam = false;
                    try { GraphLoader.FromJson(badCam.Item2); }
                    catch (FormatException) { threwBadCam = true; }
                    Check(threwBadCam, "GAP-057 GraphLoader rejects " + badCam.Item1);
                }

                // synth3d / filter3d pass.viewport round-trip (chain scope + _id_ scope + TexturePoolability).
                RenderGraph volChainLive = DslCompiler.Compile(
                    "search synth3d, filter3d, render\nnoise3d(volumeSize: x32).palette3d().render3d().write(o0)\nrender(o0)\n",
                    baseBundledReg);
                string volChainJson = DslCompiler.ToNormalizedJson(volChainLive);
                Check(volChainJson.Contains("\"viewport\":{\"width\":{\"param\":\"volumeSize_chain_0\",\"default\":64},\"height\":{\"param\":\"volumeSize_chain_0\",\"power\":2,\"default\":4096}}"),
                    "GAP-057 synth3d/filter3d normalized JSON emits scoped pass.viewport");
                RenderGraph volChainLoaded = GraphLoader.FromJson(volChainJson);
                Check(volChainLoaded.Passes.Count == volChainLive.Passes.Count, "GAP-057 volume chain pass count matches");
                for (int i = 0; i < volChainLive.Passes.Count; i++)
                {
                    Pass lp = volChainLive.Passes[i];
                    Pass jp = volChainLoaded.Passes[i];
                    Check((lp.ViewportWidth == null) == (jp.ViewportWidth == null), "GAP-057 volume pass " + i + " viewport width presence matches");
                    Check((lp.ViewportHeight == null) == (jp.ViewportHeight == null), "GAP-057 volume pass " + i + " viewport height presence matches");
                    if (lp.ViewportWidth != null)
                        Check(lp.ViewportWidth.Param == jp.ViewportWidth.Param && lp.ViewportWidth.DefaultValue == jp.ViewportWidth.DefaultValue,
                            "GAP-057 volume pass " + i + " viewport width dim matches");
                    if (lp.ViewportHeight != null)
                        Check(lp.ViewportHeight.Param == jp.ViewportHeight.Param && lp.ViewportHeight.Power == jp.ViewportHeight.Power && lp.ViewportHeight.DefaultValue == jp.ViewportHeight.DefaultValue,
                            "GAP-057 volume pass " + i + " viewport height dim matches");
                }
                Check(DslCompiler.ToNormalizedJson(volChainLoaded) == volChainJson, "GAP-057 volume chain re-serialization is byte-identical");
                var livePool = TexturePoolability.ComputePoolable(volChainLive);
                var loadedPool = TexturePoolability.ComputePoolable(volChainLoaded);
                Check(livePool.SetEquals(loadedPool), "GAP-057 TexturePoolability matches between live and GraphLoader for volume chain");

                // _id_-keyed volumeSize handoff round-trips viewport param too.
                RenderGraph volIdLive = DslCompiler.Compile(
                    "search synth3d, filter3d, render\nnoise3d(_id: \"v\", volumeSize: x32).write3d(vol0, none)\nread3d(vol0, none).palette3d().render3d().write(o0)\nrender(o0)\n",
                    baseBundledReg);
                string volIdJson = DslCompiler.ToNormalizedJson(volIdLive);
                Check(volIdJson.Contains("\"param\":\"volumeSize_id_v@synth3d.noise3d\""),
                    "GAP-057 _id_ volume viewport emits volumeSize_id_v@synth3d.noise3d");
                RenderGraph volIdLoaded = GraphLoader.FromJson(volIdJson);
                Check(DslCompiler.ToNormalizedJson(volIdLoaded) == volIdJson, "GAP-057 _id_ volume chain re-serialization is byte-identical");
                Check(TexturePoolability.ComputePoolable(volIdLive).SetEquals(TexturePoolability.ComputePoolable(volIdLoaded)),
                    "GAP-057 TexturePoolability matches for _id_ volume chain");

                // Non-clearing viewport pass refuses pooling identically before and after ToNormalizedJson -> FromJson.
                var vpPoolGraph = new RenderGraph { Id = "vp-pool", RenderSurface = "o0" };
                var vpPass1 = new Pass { Id = "p0", PassType = PassType.Effect, Namespace = "synth", Func = "solid", ProgName = "solid", Program = "p0", ViewportX = Dim.FromNumber(0), ViewportY = Dim.FromNumber(0), ViewportWidth = Dim.FromPercent(50), ViewportHeight = Dim.FromScreenDivide("div", 2) };
                vpPass1.Outputs.Add("color", "a");
                var vpPass2 = new Pass { Id = "p1", PassType = PassType.Effect, Namespace = "synth", Func = "solid", ProgName = "solid", Program = "p1" };
                vpPass2.Inputs.Add("inputTex", "a");
                vpPass2.Outputs.Add("color", "b");
                vpPoolGraph.Passes.Add(vpPass1);
                vpPoolGraph.Passes.Add(vpPass2);
                vpPoolGraph.Textures.Add("a", new TextureSpec { Width = Dim.FromScreen(), Height = Dim.FromScreen(), Format = "rgba16f" });
                vpPoolGraph.Textures.Add("b", new TextureSpec { Width = Dim.FromScreen(), Height = Dim.FromScreen(), Format = "rgba16f" });
                vpPoolGraph.Allocations.Add("a", "phys_0");
                vpPoolGraph.Allocations.Add("b", "phys_0");
                RenderGraph vpPoolLoaded = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(vpPoolGraph));
                Check(TexturePoolability.HasViewport(vpPoolLoaded.Passes[0]), "GAP-057 loaded viewport pass detected by TexturePoolability.HasViewport");
                Check(vpPoolLoaded.Passes[0].ViewportWidth.Kind == DimKind.Percent && vpPoolLoaded.Passes[0].ViewportWidth.Percent == 50,
                    "GAP-057 percent viewport dim round-trips");
                Check(vpPoolLoaded.Passes[0].ViewportHeight.Kind == DimKind.ScreenDivide && vpPoolLoaded.Passes[0].ViewportHeight.ScreenDivide == "div",
                    "GAP-057 screenDivide viewport dim round-trips");
                Check(TexturePoolability.ComputePoolable(vpPoolGraph).Count == 0 &&
                      TexturePoolability.ComputePoolable(vpPoolLoaded).Count == 0,
                    "GAP-057 non-clearing viewport pass refuses pooling identically after round-trip");
            }
            }
        }

        private static void TestBareOscKindPositional()
        {
            // All 8 stdEnums.oscKind identifiers parse as OscillatorNode in positional slot 0.
            var parseCases = new (string expr, string kindName)[]
            {
                ("osc(sine)", "sine"),
                ("osc(sine, 0, 1)", "sine"),
                ("osc(tri, 0.1, 0.9)", "tri"),
                ("osc(saw, 0.2, 0.8, 2)", "saw"),
                ("osc(sawInv, 0, 1)", "sawInv"),
                ("osc(square, 0, 1)", "square"),
                ("osc(noise, 0.1, 0.5, 2, 0.25, 7)", "noise"),
                ("osc(noise1d, 0, 1)", "noise1d"),
                ("osc(noise2d, 0, 1)", "noise2d"),
            };
            foreach (var c in parseCases)
            {
                Node parsed = ParseExpression(c.expr);
                Check(parsed is OscillatorNode osc && osc.OscType is IdentNode id && id.Name == c.kindName,
                    "bare osc kind parses as OscillatorNode: " + c.expr);
            }

            // Unknown bare positional identifier and non-oscillator kwargs stay regular CallNode.
            Check(ParseExpression("osc(bogus, 0, 1)") is CallNode bogusCall && bogusCall.Name == "osc",
                "osc(bogus, 0, 1) stays CallNode");
            Check(ParseExpression("osc(freq: 10)") is CallNode freqCall && freqCall.Name == "osc",
                "osc(freq: 10) stays CallNode");

            // Full compilation emits Oscillator uniforms matching 0bd35aa1 instead of static default 25.
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));
            var compileCases = new (string expr, double oscType, double min, double max, double speed, double offset, double seed)[]
            {
                ("osc(sine)", 0, 0, 1, 1, 0, 1),
                ("osc(sine, 0, 1)", 0, 0, 1, 1, 0, 1),
                ("osc(tri, 0.1, 0.9)", 1, 0.1, 0.9, 1, 0, 1),
                ("osc(saw, 0.2, 0.8, 2)", 2, 0.2, 0.8, 2, 0, 1),
                ("osc(sawInv, 0, 1)", 3, 0, 1, 1, 0, 1),
                ("osc(square, 0, 1)", 4, 0, 1, 1, 0, 1),
                ("osc(noise, 0.1, 0.5, 2, 0.25, 7)", 5, 0.1, 0.5, 2, 0.25, 7),
                ("osc(noise1d, 0, 1)", 5, 0, 1, 1, 0, 1),
                ("osc(noise2d, 0, 1)", 6, 0, 1, 1, 0, 1),
                ("osc(oscKind.noise2d, 0, 1)", 6, 0, 1, 1, 0, 1),
                ("osc(type: noise2d, min: 0.2, max: 0.8, speed: 2, offset: 0.15, seed: 7)", 6, 0.2, 0.8, 2, 0.15, 7),
                ("osc(type: 6, min: 0.2, max: 0.8, speed: 2, offset: 0.15, seed: 7)", 6, 0.2, 0.8, 2, 0.15, 7),
                ("osc(oscKind.sine, 0, 1)", 0, 0, 1, 1, 0, 1),
                ("osc(type: sine, min: 0.25, max: 0.75)", 0, 0.25, 0.75, 1, 0, 1),
                ("osc()", 0, 0, 1, 1, 0, 1),
            };
            foreach (var c in compileCases)
            {
                string src = "search synth\nnoise(speed: " + c.expr + ").write(o0)\nrender(o0)\n";
                var validated = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                Check(validated.Diagnostics.Count == 0, "bare osc validates with zero diagnostics: " + c.expr);
                RenderGraph graph = DslCompiler.Compile(src, reg);
                UniformValue speedVal = graph.Passes[0].Uniforms["speed"];
                JsonValue speedObj = speedVal != null ? speedVal.Object : null;
                Check(speedObj != null && speedObj.Get("type")?.AsString == "Oscillator",
                    "bare osc emits Oscillator uniform: " + c.expr);
                if (speedObj != null)
                {
                    CheckApprox(speedObj.Get("oscType").AsNumber, c.oscType, 1e-12, c.expr + " oscType");
                    CheckApprox(speedObj.Get("min").AsNumber, c.min, 1e-12, c.expr + " min");
                    CheckApprox(speedObj.Get("max").AsNumber, c.max, 1e-12, c.expr + " max");
                    CheckApprox(speedObj.Get("speed").AsNumber, c.speed, 1e-12, c.expr + " speed");
                    CheckApprox(speedObj.Get("offset").AsNumber, c.offset, 1e-12, c.expr + " offset");
                    CheckApprox(speedObj.Get("seed").AsNumber, c.seed, 1e-12, c.expr + " seed");
                }
            }
        }

        private static void TestOscNoise2d()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            // Out-of-range enum values above 6 or below 0 still emit S002 and fall back to sine (0).
            foreach (string expr in new[] { "osc(type: 7)", "osc(type: -1)" })
            {
                string src = "search synth\nnoise(speed: " + expr + ").write(o0)\nrender(o0)\n";
                var validated = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                Check(validated.Diagnostics.Exists(d => d.Code == "S002"),
                    expr + " emits S002 out-of-range diagnostic");
                RenderGraph graph = DslCompiler.Compile(src, reg);
                JsonValue speedObj = graph.Passes[0].Uniforms["speed"].Object;
                CheckApprox(speedObj.Get("oscType").AsNumber, 0, 1e-12, expr + " falls back to oscType 0");
            }

            // Reference vectors from pinned noisemaker 0bd35aa1 shaders/src/runtime/pipeline.js evaluateOscillator.
            var simpleVectors = new (string label, string json, double t, double expected)[]
            {
                ("default_t0", "{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0,\"max\":1,\"speed\":1,\"offset\":0,\"seed\":1}", 0.0, 0.50076647755848513),
                ("default_t025", "{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0,\"max\":1,\"speed\":1,\"offset\":0,\"seed\":1}", 0.25, 0.49981482401673011),
                ("speed2_off015_seed7_t037", "{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0.2,\"max\":0.8,\"speed\":2,\"offset\":0.15,\"seed\":7}", 0.37, 0.29507864732904232),
                ("seed42_speed3_t061", "{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0,\"max\":1,\"speed\":3,\"offset\":0.25,\"seed\":42}", 0.61, 0.80571383553417197),
                ("seedNeg5_speedNeg2_t04", "{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0.1,\"max\":0.9,\"speed\":-2,\"offset\":-0.3,\"seed\":-5}", 0.4, 0.65773593534169050),
                ("speed0_t03", "{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0.25,\"max\":0.75,\"speed\":0,\"offset\":0.1,\"seed\":19}", 0.3, 0.49604482044355858),
            };
            foreach (var v in simpleVectors)
            {
                JsonValue cfg = JsonValue.Parse(v.json);
                CheckApprox(Oscillators.Evaluate(cfg, v.t), v.expected, 1e-12, "Oscillators.Evaluate noise2d " + v.label);
                CheckApprox(Automation.Evaluate(cfg, v.t, null, null, null, 1000), v.expected, 1e-12, "Automation.Evaluate noise2d " + v.label);
            }

            // Integer speeds loop seamlessly between t=0 and t=1.
            JsonValue loopCfg = JsonValue.Parse("{\"type\":\"Oscillator\",\"oscType\":6,\"min\":0.2,\"max\":0.8,\"speed\":2,\"offset\":0.15,\"seed\":7}");
            CheckApprox(Oscillators.Evaluate(loopCfg, 0.0), Oscillators.Evaluate(loopCfg, 1.0), 1e-12, "Oscillators noise2d seamless loop");
            CheckApprox(Automation.Evaluate(loopCfg, 0.0, null, null, null, 1000),
                Automation.Evaluate(loopCfg, 1.0, null, null, null, 1000), 1e-12, "Automation noise2d seamless loop");

            // End-to-end compiled noise2d with automated speed (resolves speed directly at time, does not integrate).
            RenderGraph autoSpeedGraph = DslCompiler.Compile(
                "search synth\n" +
                "noise(speed: osc(type: noise2d, min: 0.1, max: 0.9, speed: osc(type: sine, min: 0.5, max: 0.75), offset: 0.2, seed: 13)).write(o0)\n" +
                "render(o0)\n",
                reg);
            JsonValue autoSpeedOsc = autoSpeedGraph.Passes[0].Uniforms["speed"].Object;
            CheckApprox(Automation.Evaluate(autoSpeedOsc, 0.35, null, null, null, 1000),
                0.11487658851525513, 1e-12, "compiled noise2d with automated speed");

            // End-to-end compiled saw whose speed is modulated by noise2d (quadrature integration over noise2d).
            RenderGraph modGraph = DslCompiler.Compile(
                "search synth\n" +
                "noise(speed: osc(type: saw, speed: osc(type: noise2d, min: 0.5, max: 0.6, speed: 2, offset: 0.1, seed: 7))).write(o0)\n" +
                "render(o0)\n",
                reg);
            JsonValue modOsc = modGraph.Passes[0].Uniforms["speed"].Object;
            CheckApprox(Automation.Evaluate(modOsc, 0.45, null, null, null, 1000),
                0.60198210165933830, 1e-12, "compiled saw speed-modulated by noise2d");
        }

        private static void TestLetDoesNotShadowAutomationEnums()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            var cases = new (string name, string src, string kind, string field, double expected, string extraField, double? extraExpected, double? nestedOscType)[]
            {
                ("let sine does not shadow bare osc()",
                    "search synth\nlet sine = 3\nnoise(speed: osc()).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("let sine does not shadow positional osc(sine)",
                    "search synth\nlet sine = 3\nnoise(speed: osc(sine)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("let sine does not shadow osc(type: sine, speed: sine)",
                    "search synth\nlet sine = 3\nnoise(speed: osc(type: sine, speed: sine)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, "speed", 3, null),
                ("let sine does not shadow osc(oscKind.sine)",
                    "search synth\nlet sine = 3\nnoise(speed: osc(oscKind.sine)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("let oscKind does not shadow osc() or osc(oscKind.sine)",
                    "search synth\nlet oscKind = 3\nnoise(speed: osc(oscKind.sine)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("let oscKind does not shadow bare osc()",
                    "search synth\nlet oscKind = 3\nnoise(speed: osc()).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("let oscType does not shadow osc(type: oscType.linear)",
                    "search synth\nlet oscType = 3\nnoise(speed: osc(type: oscType.linear)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 1, null, null, null),
                ("let sine does not shadow osc(sine) stored in another let",
                    "search synth\nlet sine = 3\nlet x = osc(sine)\nnoise(speed: x).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("let sine does not shadow nested osc(sine) inside speed:",
                    "search synth\nlet sine = 3\nnoise(speed: osc(type: saw, speed: osc(sine))).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 2, null, null, 0),
                ("let low does not shadow audio(low, min: low)",
                    "search synth\nlet low = 0.5\nnoise(speed: audio(low, min: low)).write(o0)\nrender(o0)\n",
                    "Audio", "band", 0, "min", 0.5, null),
                ("let audioBand does not shadow audio(audioBand.low)",
                    "search synth\nlet audioBand = 1\nnoise(speed: audio(audioBand.low)).write(o0)\nrender(o0)\n",
                    "Audio", "band", 0, null, null, null),
                ("let velocity does not shadow default midi(1)",
                    "search synth\nlet velocity = 1\nnoise(speed: midi(1)).write(o0)\nrender(o0)\n",
                    "Midi", "mode", 4, null, null, null),
                ("let velocity does not shadow midi(velocity, velocity, sensitivity: velocity)",
                    "search synth\nlet velocity = 2\nnoise(speed: midi(velocity, velocity, sensitivity: velocity)).write(o0)\nrender(o0)\n",
                    "Midi", "mode", 4, "channel", 2, null),
                ("let midiMode does not shadow midi(1, midiMode.velocity)",
                    "search synth\nlet midiMode = 1\nnoise(speed: midi(1, midiMode.velocity)).write(o0)\nrender(o0)\n",
                    "Midi", "mode", 4, null, null, null),
                ("let lower does not shadow midi(zone: lower)",
                    "search synth\nlet lower = 1\nnoise(speed: midi(zone: lower)).write(o0)\nrender(o0)\n",
                    "Midi", "zone", 0, null, null, null),
                ("let midiZone does not shadow midi(zone: midiZone.lower)",
                    "search synth\nlet midiZone = 1\nnoise(speed: midi(zone: midiZone.lower)).write(o0)\nrender(o0)\n",
                    "Midi", "zone", 0, null, null, null),
                ("read-before-let does not fire S003 on osc(sine)",
                    "search synth\nnoise(speed: osc(sine)).write(o0)\nlet sine = 3\nrender(o0)\n",
                    "Oscillator", "oscType", 0, null, null, null),
                ("read-before-let does not fire S003 on audio(low)",
                    "search synth\nnoise(speed: audio(low)).write(o0)\nlet low = 1\nrender(o0)\n",
                    "Audio", "band", 0, null, null, null),
                ("read-before-let does not fire S003 on midi(1, velocity)",
                    "search synth\nnoise(speed: midi(1, velocity)).write(o0)\nlet velocity = 1\nrender(o0)\n",
                    "Midi", "mode", 4, null, null, null),
                ("non-enum let variable k still substitutes into osc(type: k)",
                    "search synth\nlet k = 2\nnoise(speed: osc(type: k)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 2, null, null, null),
                ("non-enum let member k still substitutes into osc(type: k)",
                    "search synth\nlet k = oscKind.saw\nnoise(speed: osc(type: k)).write(o0)\nrender(o0)\n",
                    "Oscillator", "oscType", 2, null, null, null),
            };

            foreach (var c in cases)
            {
                var validated = Validator.Validate(Parser.Parse(Lexer.Lex(c.src), reg), reg);
                Check(validated.Diagnostics.Count == 0,
                    c.name + " validates with zero diagnostics (got " +
                    (validated.Diagnostics.Count > 0 ? validated.Diagnostics[0].Code + ":" + validated.Diagnostics[0].Message : "0") + ")");
                if (validated.Diagnostics.Count > 0) continue;
                RenderGraph graph = DslCompiler.Compile(c.src, reg);
                JsonValue speedObj = graph.Passes[0].Uniforms["speed"].Object;
                Check(speedObj != null && speedObj.Get("type")?.AsString == c.kind,
                    c.name + " produces " + c.kind);
                if (speedObj != null)
                {
                    JsonValue fieldVal = speedObj.Get(c.field);
                    Check(fieldVal != null && fieldVal.Kind == JsonKind.Number && Math.Abs(fieldVal.AsNumber - c.expected) <= 1e-12,
                        c.name + " " + c.field + " expected " + c.expected + " got " +
                        (fieldVal != null && fieldVal.Kind == JsonKind.Number ? fieldVal.AsNumber.ToString() : "non-number"));
                    if (c.extraField != null && c.extraExpected.HasValue)
                        CheckApprox(speedObj.Get(c.extraField).AsNumber, c.extraExpected.Value, 1e-12, c.name + " " + c.extraField);
                    if (c.nestedOscType.HasValue)
                        CheckApprox(speedObj.Get("speed").Get("oscType").AsNumber, c.nestedOscType.Value, 1e-12, c.name + " nested speed oscType");
                }
            }

            // Read-before-let still emits S003 on non-enum fields and non-enum variables in enum slots.
            foreach (var bad in new[]
            {
                ("read-before-let S003 on osc(type: sine, speed: sine)",
                    "search synth\nnoise(speed: osc(type: sine, speed: sine)).write(o0)\nlet sine = 3\nrender(o0)\n"),
                ("read-before-let S003 on non-enum osc(type: k)",
                    "search synth\nnoise(speed: osc(type: k)).write(o0)\nlet k = 2\nrender(o0)\n"),
            })
            {
                var validated = Validator.Validate(Parser.Parse(Lexer.Lex(bad.Item2), reg), reg);
                Check(validated.Diagnostics.Exists(d => d.Code == "S003"), bad.Item1);
            }
        }

        private static void TestRecursiveLetCalls()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));
            const string preamble = "search synth, mixer, filter\n";
            const string output = "\nrender(o0)\n";
            var cycles = new[]
            {
                "let a = channelCombine(rTex: a())\na().write(o0)",
                "let a = channelCombine(rTex: b())\nlet b = channelCombine(gTex: a())\na().write(o0)",
                "let a = channelCombine(rTex: noise().blendMode(blendTex: a().blur()))\na().write(o0)"
            };
            foreach (string body in cycles)
            {
                try
                {
                    DslCompiler.Compile(preamble + body + output, reg);
                    Check(false, "recursive let compiled: " + body);
                }
                catch (CompileException ex)
                {
                    Check(ex.Diagnostics != null && ex.Diagnostics.Exists(d =>
                        d.Code == "S001" && d.Message.Contains("Recursive let")),
                        "recursive let reported as a compile diagnostic: " + body);
                }
            }

            // Separate uses of one binding may nest, override a default, or refer
            // to the previous declaration of a shadowed name.
            var valid = new (string body, int mixers)[]
            {
                ("let a = channelCombine()\na(rTex: a(rTex: noise()), gTex: a()).write(o0)", 3),
                ("let a = channelCombine(rTex: a())\na(rTex: noise()).write(o0)", 1),
                ("let a = noise()\nlet a = channelCombine(rTex: a())\na().write(o0)", 1),
                ("let b = channelCombine(rTex: b())\nlet d = channelCombine(gTex: b)\nlet b = noise()\nd().write(o0)", 3)
            };
            foreach (var test in valid)
            {
                string src = preamble + test.body + output;
                var result = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                Check(result.Diagnostics.Count == 0, "finite let validates cleanly: " + test.body);
                var graph = DslCompiler.Compile(src, reg);
                Check(graph.Passes.FindAll(p => p.EffectKey == "mixer.channelCombine").Count == test.mixers,
                    "all finite let calls compile: " + test.body);
            }
        }

        private static void TestLetChainBindingsWithoutS006()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            // Unused and used generator+effect chains in let bindings compile without bogus S006,
            // and keep seeded draw keys (seed 5 -> noise seed 57) matching the pinned authority.
            var okCases = new (string name, string src, int expectedNoisePasses, double? expectedSeed)[]
            {
                ("unused let generator+effect chain",
                    "search synth, filter\nlet v = noise().blur()\nsolid().write(o0)\nrender(o0)\n",
                    0, null),
                ("used let chain in named surface arg",
                    "search synth, filter, mixer\nseed 5\nlet v = noise().blur()\nsolid().blendMode(blendTex: v).write(o0)\nrender(o0)\n",
                    1, 57),
                ("used let chain in positional surface arg",
                    "search synth, filter, mixer\nseed 5\nlet v = noise().blur()\nsolid().blendMode(v).write(o0)\nrender(o0)\n",
                    1, 57),
                ("used let chain twice keeps identical let-scoped seed",
                    "search synth, filter, mixer\nseed 5\nlet v = noise().blur()\nsolid().blendMode(blendTex: v).write(o1)\nsolid().blendMode(blendTex: v).write(o0)\nrender(o0)\n",
                    2, 57),
                ("multi-step let chain noise().invert().blur()",
                    "search synth, filter, mixer\nseed 5\nlet v = noise().invert().blur()\nsolid().blendMode(blendTex: v).write(o0)\nrender(o0)\n",
                    1, 57),
                ("aliased let chain keeps original let-scoped seed",
                    "search synth, filter, mixer\nseed 5\nlet v = noise().blur()\nlet w = v\nsolid().blendMode(blendTex: w).write(o0)\nrender(o0)\n",
                    1, 57),
                ("let chain calling earlier partial a().blur()",
                    "search synth, filter, mixer\nseed 5\nlet a = noise()\nlet b = a().blur()\nsolid().blendMode(blendTex: b).write(o0)\nrender(o0)\n",
                    1, 78),
                ("let calling earlier partial v()",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v()\nsolid().blendMode(blendTex: w).write(o0)\nrender(o0)\n",
                    1, 77),
                ("let chain calling earlier partial v().blur()",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v().blur()\nsolid().blendMode(blendTex: w).write(o0)\nrender(o0)\n",
                    1, 77),
                ("let calling earlier partial with arg override v(octaves: 2).blur()",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v(octaves: 2).blur()\nsolid().blendMode(blendTex: w).write(o0)\nrender(o0)\n",
                    1, 77),
                ("let aliasing derived partial call keeps derived let seed",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v()\nlet z = w\nsolid().blendMode(blendTex: z).write(o0)\nrender(o0)\n",
                    1, 77),
                ("let calling derived partial call re-keys under third let",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v()\nlet z = w()\nsolid().blendMode(blendTex: z).write(o0)\nrender(o0)\n",
                    1, 49),
                ("let calling earlier partial with inherited _id re-keys under outer let",
                    "search synth, filter, mixer\nseed 5\nlet a = noise(_id: \"n\")\nlet b = a().blur()\nsolid().blendMode(blendTex: b).write(o0)\nrender(o0)\n",
                    1, 40),
                ("let calling earlier partial with explicit call-site _id re-keys under outer let",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v(_id: \"k\").blur()\nsolid().blendMode(blendTex: w).write(o0)\nrender(o0)\n",
                    1, 24),
                ("let calling earlier partial with explicit seed override keeps explicit seed",
                    "search synth, filter, mixer\nseed 5\nlet v = noise()\nlet w = v(seed: 9).blur()\nsolid().blendMode(blendTex: w).write(o0)\nrender(o0)\n",
                    1, 9),
                ("let chain with _id used once compiles",
                    "search synth, filter, mixer\nlet v = noise(_id: \"n\").blur()\nsolid().blendMode(blendTex: v).write(o0)\nrender(o0)\n",
                    1, 1),
            };

            foreach (var c in okCases)
            {
                var validated = Validator.Validate(Parser.Parse(Lexer.Lex(c.src), reg), reg);
                Check(validated.Diagnostics.Count == 0,
                    c.name + " validates without diagnostics (got " +
                    (validated.Diagnostics.Count > 0 ? validated.Diagnostics[0].Code + ":" + validated.Diagnostics[0].Message : "0") + ")");
                if (validated.Diagnostics.Count > 0) continue;

                RenderGraph graph = DslCompiler.Compile(c.src, reg);
                var noisePasses = graph.Passes.FindAll(p => p.EffectKey == "synth.noise");
                Check(noisePasses.Count == c.expectedNoisePasses,
                    c.name + " noise pass count expected " + c.expectedNoisePasses + " got " + noisePasses.Count);
                if (c.expectedSeed.HasValue)
                {
                    foreach (Pass np in noisePasses)
                    {
                        Check(np.Uniforms.TryGetValue("seed", out UniformValue uv)
                            && Math.Abs(uv.Number - c.expectedSeed.Value) <= 1e-12,
                            c.name + " noise seed expected " + c.expectedSeed.Value + " got " +
                            (np.Uniforms.ContainsKey("seed") ? np.Uniforms["seed"].Number.ToString() : "missing"));
                    }
                }
            }

            // Reusing a let chain that carries _id still raises S011.
            var reuseId = Validator.Validate(Parser.Parse(Lexer.Lex(
                "search synth, filter, mixer\nlet v = noise(_id: \"n\").blur()\nsolid().blendMode(blendTex: v).write(o1)\nsolid().blendMode(blendTex: v).write(o0)\nrender(o0)\n"), reg), reg);
            Check(reuseId.Diagnostics.Exists(d => d.Code == "S011"),
                "reused let chain with _id still emits S011");

            // Top-level starter chains missing write() still emit S006 (and S001).
            foreach (var bad in new[]
            {
                ("top-level generator+effect chain missing write() emits S006",
                    "search synth, filter\nnoise().blur()\nrender(o0)\n"),
                ("top-level single generator missing write() emits S006",
                    "search synth\nnoise()\nrender(o0)\n"),
            })
            {
                var validated = Validator.Validate(Parser.Parse(Lexer.Lex(bad.Item2), reg), reg);
                Check(validated.Diagnostics.Exists(d => d.Code == "S006"), bad.Item1);
                Check(validated.Diagnostics.Exists(d => d.Code == "S001"), bad.Item1 + " (plus S001)");
            }
        }

        private static void TestLetArgScopeSeeds()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            // Reference vectors verified against pinned noisemaker 0bd35aa1 validator.js:
            // call-site surface arguments passed to a let-bound effect draw under the let's
            // call-site key (elementKeyHere) even when `_seed:` restarts elementKey, while
            // surface arguments written inside the let draw under elementKey.
            var cases = new (string name, string src, double[] expectedSeeds)[]
            {
                ("headline repro: let blendMode(_seed: 3) with call-site blendTex: noise()",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("headline repro without top-level seed directive",
                    "search synth, mixer\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 1, 32 }),
                ("arg written in let with let _seed: 3 uses restarted elementKey",
                    "search synth, mixer\nseed 5\nlet f = blendMode(blendTex: noise(), _seed: 3)\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 42, 9 }),
                ("arg written in let without top-level seed directive",
                    "search synth, mixer\nlet f = blendMode(blendTex: noise(), _seed: 3)\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 1, 9 }),
                ("arg written in let with call-site _seed: 3",
                    "search synth, mixer\nseed 5\nlet f = blendMode(blendTex: noise())\nnoise().f(_seed: 3).write(o0)\nrender(o0)\n",
                    new double[] { 42, 9 }),
                ("call-site arg with call-site _seed: 3",
                    "search synth, mixer\nseed 5\nlet f = blendMode()\nnoise().f(blendTex: noise(), _seed: 3).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("call-site arg with call-site _seed: 3 and no seed directive",
                    "search synth, mixer\nlet f = blendMode()\nnoise().f(blendTex: noise(), _seed: 3).write(o0)\nrender(o0)\n",
                    new double[] { 1, 32 }),
                ("call-site _seed: 7 overrides let _seed: 3",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise(), _seed: 7).write(o0)\nrender(o0)\n",
                    new double[] { 84, 67 }),
                ("unseeded let with call-site arg",
                    "search synth, mixer\nseed 5\nlet f = blendMode()\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 61 }),
                ("unseeded let with let-written arg",
                    "search synth, mixer\nseed 5\nlet f = blendMode(blendTex: noise())\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 42, 61 }),
                ("positional surface arg at call site",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("positional surface arg in let with call-site _seed: 3",
                    "search synth, mixer\nseed 5\nlet f = blendMode(noise())\nnoise().f(_seed: 3).write(o0)\nrender(o0)\n",
                    new double[] { 42, 9 }),
                ("multi-step chain arg at call site",
                    "search synth, filter, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise().blur()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("multi-step chain arg in let",
                    "search synth, filter, mixer\nseed 5\nlet f = blendMode(blendTex: noise().blur(), _seed: 3)\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 42, 9 }),
                ("nested surface args at call site",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise().blendMode(blendTex: noise())).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32, 36 }),
                ("three-deep nested surface args at call site",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise().blendMode(blendTex: noise().blendMode(blendTex: noise()))).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32, 36, 92 }),
                ("nested surface arg at call site with inner _seed: 11",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise().blendMode(_seed: 11, blendTex: noise())).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32, 13 }),
                ("nested surface args written in let",
                    "search synth, mixer\nseed 5\nlet f = blendMode(blendTex: noise().blendMode(blendTex: noise()), _seed: 3)\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 69, 9, 54 }),
                ("call-site arg calling another let g()",
                    "search synth, mixer\nseed 5\nlet g = noise()\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: g()).write(o0)\nrender(o0)\n",
                    new double[] { 42, 1 }),
                ("call-site arg referencing bare let g",
                    "search synth, mixer\nseed 5\nlet g = noise()\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: g).write(o0)\nrender(o0)\n",
                    new double[] { 42, 1 }),
                ("call-site chain headed by let g() uses elementKey for nested call",
                    "search synth, mixer\nseed 5\nlet g = noise()\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: g().blendMode(blendTex: noise())).write(o0)\nrender(o0)\n",
                    new double[] { 42, 1, 54 }),
                ("call-site chain with non-let head and let tail",
                    "search synth, filter, mixer\nseed 5\nlet h = blur()\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise().h()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("outer let wrapping seeded let with surface arg",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nlet g = f(blendTex: noise())\nnoise().g().write(o0)\nrender(o0)\n",
                    new double[] { 42, 9 }),
                ("call-site arg overriding outer let wrapped arg with _seed: 7",
                    "search synth, filter, mixer\nseed 12\nlet a = cell().blur()\nlet f = blendMode(_seed: 3)\nlet g = f(blendTex: a())\nnoise().g(_seed: 7, blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 24, 61 }),
                ("call-site _id on seeded let call",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(_id: \"b\", blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 48 }),
                ("let-side _id on seeded let call",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_id: \"b\", _seed: 3)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 48 }),
                ("call-site _id colliding with let own name",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(_id: \"blendMode_1\", blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 89 }),
                ("chained calls to seeded let with distinct call-site _ids",
                    "search synth, mixer\nseed 5\nlet a = blendMode(_seed: 3)\nnoise().a(_id: \"x\", blendTex: noise()).a(_id: \"y\", blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 36, 45 }),
                ("two uses of seeded let with call-site args",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise()).write(o1)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32, 69, 32 }),
                ("call-site arg overriding let-written arg",
                    "search synth, mixer\nseed 5\nlet f = blendMode(blendTex: noise(), _seed: 3)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 42, 32 }),
                ("edge case _seed: 0 with seed 5",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 0)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 7 }),
                ("edge case _seed: 0 without seed directive",
                    "search synth, mixer\nlet f = blendMode(_seed: 0)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 1, 7 }),
                ("from() namespace override in call-site arg",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: from(synth, noise())).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("from() namespace override in let-written arg",
                    "search synth, mixer\nseed 5\nlet f = blendMode(blendTex: from(synth, noise()), _seed: 3)\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 42, 9 }),
                ("let scalar variable as _seed in let",
                    "search synth, mixer\nseed 5\nlet s = 3\nlet f = blendMode(_seed: s)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("let scalar variable inside call-site surface arg",
                    "search synth, mixer\nseed 5\nlet k = 4\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise(scaleX: k)).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32 }),
                ("nested unseeded let inside call-site arg of seeded let",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nlet h = blendMode()\nnoise().f(blendTex: noise().h(blendTex: noise())).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32, 13 }),
                ("nested seeded let inside call-site arg of seeded let",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nlet h = blendMode(_seed: 11)\nnoise().f(blendTex: noise().h(blendTex: noise())).write(o0)\nrender(o0)\n",
                    new double[] { 84, 32, 76 }),
                ("nested unseeded let with let-written arg inside seeded let",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nlet h = blendMode(blendTex: noise())\nnoise().f(blendTex: noise().h()).write(o0)\nrender(o0)\n",
                    new double[] { 42, 32, 13 }),
                ("redeclared seeded let uses #2 key",
                    "search synth, mixer\nseed 5\nlet f = blendMode(_seed: 3)\nlet f = blendMode(_seed: 3)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 58 }),
                ("aliased let b = a keeps original let:a scope key",
                    "search synth, mixer\nseed 5\nlet a = blendMode(_seed: 3)\nlet b = a\nnoise().b(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 79 }),
                ("derived let b = a() re-keys under let:b scope key",
                    "search synth, mixer\nseed 5\nlet a = blendMode(_seed: 3)\nlet b = a()\nnoise().b(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 63 }),
                ("renamed op composite with call-site arg",
                    "search synth, mixer\nseed 5\nlet f = composite(_seed: 3)\nnoise().f(blendTex: noise()).write(o0)\nrender(o0)\n",
                    new double[] { 84, 3 }),
                ("renamed op composite with let-written arg",
                    "search synth, mixer\nseed 5\nlet f = composite(blendTex: noise(), _seed: 3)\nnoise().f().write(o0)\nrender(o0)\n",
                    new double[] { 42, 4 }),
                ("deprecated param alias tex: at call site on alphaMask(_seed: 1)",
                    "search synth, filter, mixer\nseed 6\nlet f = alphaMask(_seed: 1)\nnoise().f(tex: cell().blur()).write(o0)\nrender(o0)\n",
                    new double[] { 72, 45 }),
                ("cell().blur().invert() chain at call site",
                    "search synth, filter, mixer\nseed 9\nlet f = blendMode(_seed: 2)\nnoise(scaleX: 4).f(blendTex: cell().blur().invert()).write(o0)\nrender(o0)\n",
                    new double[] { 31, 70 }),
                ("cell().blur() written in outer let g = f(...)",
                    "search synth, filter, mixer\nseed 9\nlet f = blendMode(_seed: 2)\nlet g = f(blendTex: cell().blur())\nnoise().g().write(o0)\nrender(o0)\n",
                    new double[] { 31, 16 }),
            };

            foreach (var c in cases)
            {
                RenderGraph graph = DslCompiler.Compile(c.src, reg);
                var seededPasses = graph.Passes.FindAll(p => p.EffectKey == "synth.noise" || p.EffectKey == "synth.cell");
                Check(seededPasses.Count == c.expectedSeeds.Length,
                    c.name + " pass count expected " + c.expectedSeeds.Length + " got " + seededPasses.Count);
                int count = Math.Min(seededPasses.Count, c.expectedSeeds.Length);
                for (int i = 0; i < count; i++)
                {
                    double actual = seededPasses[i].Uniforms.TryGetValue("seed", out UniformValue uv) ? uv.Number : double.NaN;
                    Check(Math.Abs(actual - c.expectedSeeds[i]) <= 1e-12,
                        c.name + " pass[" + i + "] seed expected " + c.expectedSeeds[i] + " got " + actual);
                }
            }
        }

        private static void TestLightingHeightTexBinding()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            string header =
                "search synth, filter\n" +
                "noise(seed: 1).write(o1)\n" +
                "noise(seed: 2).write(o2)\n";

            string srcO1 = header + "solid().lighting(heightTex: read(o1)).write(o0)\nrender(o0)\n";
            string srcO2 = header + "solid().lighting(heightTex: read(o2)).write(o0)\nrender(o0)\n";
            string srcOmitted = header + "solid().lighting().write(o0)\nrender(o0)\n";

            var valO1 = Validator.Validate(Parser.Parse(Lexer.Lex(srcO1), reg), reg);
            var valO2 = Validator.Validate(Parser.Parse(Lexer.Lex(srcO2), reg), reg);
            var valOmitted = Validator.Validate(Parser.Parse(Lexer.Lex(srcOmitted), reg), reg);
            Check(valO1.Diagnostics.Count == 0, "lighting(heightTex: read(o1)) validates with zero diagnostics");
            Check(valO2.Diagnostics.Count == 0, "lighting(heightTex: read(o2)) validates with zero diagnostics");
            Check(valOmitted.Diagnostics.Count == 0, "lighting() omitted heightTex validates with zero diagnostics");

            RenderGraph graphO1 = DslCompiler.Compile(srcO1, reg);
            RenderGraph graphO2 = DslCompiler.Compile(srcO2, reg);
            RenderGraph graphOmitted = DslCompiler.Compile(srcOmitted, reg);

            Pass solidO1 = graphO1.Passes.Find(p => p.EffectKey == "synth.solid");
            Pass passO1 = graphO1.Passes.Find(p => p.EffectKey == "filter.lighting");
            Pass passO2 = graphO2.Passes.Find(p => p.EffectKey == "filter.lighting");
            Pass passOmitted = graphOmitted.Passes.Find(p => p.EffectKey == "filter.lighting");
            Check(solidO1 != null && passO1 != null && passO2 != null && passOmitted != null,
                "real filter.lighting and upstream synth.solid passes compiled for all three cases");
            if (solidO1 == null || passO1 == null || passO2 == null || passOmitted == null) return;

            string solidOut = solidO1.Outputs.TryGetValue("color", out string sOut) ? sOut : null;
            Check(!string.IsNullOrEmpty(solidOut)
                && passO1.Inputs.TryGetValue("inputTex", out string inO1) && inO1 == solidOut
                && passO2.Inputs.TryGetValue("inputTex", out string inO2) && inO2 == solidOut
                && passOmitted.Inputs.TryGetValue("inputTex", out string inOmitted) && inOmitted == solidOut,
                "lighting inputTex stays bound to upstream solid output across heightTex variants");
            Check(passO1.Inputs.TryGetValue("heightMap", out string hmO1) && hmO1 == "global_o1" && hmO1 != solidOut,
                "lighting(heightTex: read(o1)) binds heightMap to global_o1 independently of inputTex");
            Check(passO2.Inputs.TryGetValue("heightMap", out string hmO2) && hmO2 == "global_o2" && hmO2 != solidOut && hmO2 != hmO1,
                "lighting(heightTex: read(o2)) changes heightMap to global_o2 independently of inputTex");
            Check(passOmitted.Inputs.TryGetValue("heightMap", out string hmOmitted) && hmOmitted == solidOut && hmOmitted != hmO1 && hmOmitted != hmO2,
                "omitted lighting() binds heightMap to upstream chain inputTex");
            Check(!passO1.Inputs.ContainsKey("heightTex") && !passO2.Inputs.ContainsKey("heightTex") && !passOmitted.Inputs.ContainsKey("heightTex"),
                "lighting pass inputs bind shader slot heightMap rather than raw parameter key heightTex");

            RenderGraph loadedO1 = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(graphO1));
            RenderGraph loadedO2 = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(graphO2));
            RenderGraph loadedOmitted = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(graphOmitted));
            Pass loadedPassO1 = loadedO1.Passes.Find(p => p.EffectKey == "filter.lighting");
            Pass loadedPassO2 = loadedO2.Passes.Find(p => p.EffectKey == "filter.lighting");
            Pass loadedPassOmitted = loadedOmitted.Passes.Find(p => p.EffectKey == "filter.lighting");
            Check(loadedPassO1 != null
                && loadedPassO1.Inputs.TryGetValue("inputTex", out string lInO1) && lInO1 == solidOut
                && loadedPassO1.Inputs.TryGetValue("heightMap", out string lHmO1) && lHmO1 == "global_o1",
                "normalized export preserves lighting heightMap=global_o1 and inputTex");
            Check(loadedPassO2 != null
                && loadedPassO2.Inputs.TryGetValue("inputTex", out string lInO2) && lInO2 == solidOut
                && loadedPassO2.Inputs.TryGetValue("heightMap", out string lHmO2) && lHmO2 == "global_o2",
                "normalized export preserves lighting heightMap=global_o2 and inputTex");
            Check(loadedPassOmitted != null
                && loadedPassOmitted.Inputs.TryGetValue("inputTex", out string lInOmitted) && lInOmitted == solidOut
                && loadedPassOmitted.Inputs.TryGetValue("heightMap", out string lHmOmitted) && lHmOmitted == solidOut,
                "normalized export preserves omitted lighting heightMap=inputTex");
        }

        private static void TestLabelledFeedbackReorder()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            string beforeSrc =
                "search synth, filter\n" +
                "noise(seed: 1).feedback(_id: \"fbA\").blur().feedback(_id: \"fbB\").write(o0)\n" +
                "render(o0)\n";
            string afterSrc =
                "search synth, filter\n" +
                "noise(seed: 1).blur().feedback(_id: \"fbB\").feedback(_id: \"fbA\").write(o0)\n" +
                "render(o0)\n";

            var valBefore = Validator.Validate(Parser.Parse(Lexer.Lex(beforeSrc), reg), reg);
            var valAfter = Validator.Validate(Parser.Parse(Lexer.Lex(afterSrc), reg), reg);
            Check(valBefore.Diagnostics.Count == 0 && valAfter.Diagnostics.Count == 0,
                "labelled feedback reorder programs validate with zero diagnostics");

            RenderGraph before = DslCompiler.Compile(beforeSrc, reg);
            RenderGraph after = DslCompiler.Compile(afterSrc, reg);

            string expectedStateA = Expander.ElementStateKey("fbA", "filter.feedback");
            string expectedStateB = Expander.ElementStateKey("fbB", "filter.feedback");
            string expectedTexA = expectedStateA + "__selfTex";
            string expectedTexB = expectedStateB + "__selfTex";

            Pass mainBeforeA = before.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateA && p.Inputs.ContainsKey("selfTex"));
            Pass copyBeforeA = before.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateA && !p.Inputs.ContainsKey("selfTex"));
            Pass mainBeforeB = before.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateB && p.Inputs.ContainsKey("selfTex"));
            Pass copyBeforeB = before.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateB && !p.Inputs.ContainsKey("selfTex"));

            Pass mainAfterA = after.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateA && p.Inputs.ContainsKey("selfTex"));
            Pass copyAfterA = after.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateA && !p.Inputs.ContainsKey("selfTex"));
            Pass mainAfterB = after.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateB && p.Inputs.ContainsKey("selfTex"));
            Pass copyAfterB = after.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == expectedStateB && !p.Inputs.ContainsKey("selfTex"));

            Check(mainBeforeA != null && copyBeforeA != null && mainBeforeB != null && copyBeforeB != null
                && mainAfterA != null && copyAfterA != null && mainAfterB != null && copyAfterB != null,
                "labelled feedback passes retain StateId before and after reorder");
            if (mainBeforeA == null || copyBeforeA == null || mainBeforeB == null || copyBeforeB == null
                || mainAfterA == null || copyAfterA == null || mainAfterB == null || copyAfterB == null)
                return;

            Check(mainBeforeA.NodeId != mainAfterA.NodeId && mainBeforeB.NodeId != mainAfterB.NodeId,
                "graph reorder actually changes positional NodeId for both labelled feedbacks");
            Check(before.Passes.IndexOf(mainBeforeA) < before.Passes.IndexOf(mainBeforeB)
                && after.Passes.IndexOf(mainAfterB) < after.Passes.IndexOf(mainAfterA),
                "graph reorder swaps execution order of fbA and fbB");

            Check(before.Textures.ContainsKey(expectedTexA) && after.Textures.ContainsKey(expectedTexA)
                && before.Textures.ContainsKey(expectedTexB) && after.Textures.ContainsKey(expectedTexB),
                "labelled feedback _selfTex texture keys survive reorder in graph.Textures");
            Check(mainBeforeA.Inputs["selfTex"] == expectedTexA
                && copyBeforeA.Outputs.TryGetValue("fragColor", out string outBeforeA) && outBeforeA == expectedTexA
                && mainAfterA.Inputs["selfTex"] == expectedTexA
                && copyAfterA.Outputs.TryGetValue("fragColor", out string outAfterA) && outAfterA == expectedTexA,
                "fbA selfTex read and write keep identical _id-keyed texture across reorder");
            Check(mainBeforeB.Inputs["selfTex"] == expectedTexB
                && copyBeforeB.Outputs.TryGetValue("fragColor", out string outBeforeB) && outBeforeB == expectedTexB
                && mainAfterB.Inputs["selfTex"] == expectedTexB
                && copyAfterB.Outputs.TryGetValue("fragColor", out string outAfterB) && outAfterB == expectedTexB,
                "fbB selfTex read and write keep identical _id-keyed texture across reorder");

            // Cross-frame selfTex reads before writes must be refused from pooling so runtime resolves dedicated texId-keyed RTs.
            var poolBefore = TexturePoolability.ComputePoolable(before);
            var poolAfter = TexturePoolability.ComputePoolable(after);
            Check(!poolBefore.Contains(expectedTexA) && !poolBefore.Contains(expectedTexB)
                && !poolAfter.Contains(expectedTexA) && !poolAfter.Contains(expectedTexB),
                "labelled feedback _selfTex textures are refused from pooling before and after reorder");

            // Normalized export JSON round-trip preserves exact _id-keyed selfTex bindings and non-poolability.
            RenderGraph loadedBefore = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(before));
            RenderGraph loadedAfter = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(after));
            Pass lMainBeforeA = loadedBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Inputs.TryGetValue("selfTex", out string t) && t == expectedTexA);
            Pass lCopyBeforeA = loadedBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Outputs.TryGetValue("fragColor", out string t) && t == expectedTexA);
            Pass lMainAfterA = loadedAfter.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Inputs.TryGetValue("selfTex", out string t) && t == expectedTexA);
            Pass lCopyAfterA = loadedAfter.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Outputs.TryGetValue("fragColor", out string t) && t == expectedTexA);
            Pass lMainBeforeB = loadedBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Inputs.TryGetValue("selfTex", out string t) && t == expectedTexB);
            Pass lCopyBeforeB = loadedBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Outputs.TryGetValue("fragColor", out string t) && t == expectedTexB);
            Pass lMainAfterB = loadedAfter.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Inputs.TryGetValue("selfTex", out string t) && t == expectedTexB);
            Pass lCopyAfterB = loadedAfter.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Outputs.TryGetValue("fragColor", out string t) && t == expectedTexB);
            Check(lMainBeforeA != null && lCopyBeforeA != null && lMainAfterA != null && lCopyAfterA != null
                && lMainBeforeB != null && lCopyBeforeB != null && lMainAfterB != null && lCopyAfterB != null
                && loadedBefore.Textures.ContainsKey(expectedTexA) && loadedAfter.Textures.ContainsKey(expectedTexA)
                && loadedBefore.Textures.ContainsKey(expectedTexB) && loadedAfter.Textures.ContainsKey(expectedTexB),
                "normalized export preserves _id-keyed feedback _selfTex read/write bindings across reorder");
            var poolLoadedBefore = TexturePoolability.ComputePoolable(loadedBefore);
            var poolLoadedAfter = TexturePoolability.ComputePoolable(loadedAfter);
            Check(!poolLoadedBefore.Contains(expectedTexA) && !poolLoadedBefore.Contains(expectedTexB)
                && !poolLoadedAfter.Contains(expectedTexA) && !poolLoadedAfter.Contains(expectedTexB),
                "normalized export preserves non-poolability of labelled feedback _selfTex across reorder");

            // Unlabelled feedback control changes positional _selfTex key when reordered.
            RenderGraph unlabBefore = DslCompiler.Compile("search synth, filter\nnoise(seed: 1).feedback().blur().write(o0)\nrender(o0)\n", reg);
            RenderGraph unlabAfter = DslCompiler.Compile("search synth, filter\nnoise(seed: 1).blur().feedback().write(o0)\nrender(o0)\n", reg);
            Pass unlabMainBefore = unlabBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Inputs.ContainsKey("selfTex"));
            Pass unlabMainAfter = unlabAfter.Passes.Find(p => p.EffectKey == "filter.feedback" && p.Inputs.ContainsKey("selfTex"));
            Check(unlabMainBefore != null && unlabMainAfter != null
                && unlabMainBefore.StateId == null && unlabMainAfter.StateId == null
                && unlabMainBefore.Inputs["selfTex"] == unlabMainBefore.NodeId + "__selfTex"
                && unlabMainAfter.Inputs["selfTex"] == unlabMainAfter.NodeId + "__selfTex"
                && unlabMainBefore.Inputs["selfTex"] != unlabMainAfter.Inputs["selfTex"],
                "unlabelled feedback control shifts positional _selfTex key on reorder");

            // Labelled "hero" feedback reads and writes survive inserting a leading noise().write(o1) chain
            // and remain distinct from a second labelled feedback instance.
            string heroBeforeSrc =
                "search synth, filter\n" +
                "noise(seed: 1).feedback(_id: \"hero\").write(o0)\n" +
                "render(o0)\n";
            string heroAfterInsertSrc =
                "search synth, filter\n" +
                "noise().write(o1)\n" +
                "noise(seed: 1).feedback(_id: \"hero\").write(o0)\n" +
                "render(o0)\n";
            string heroWithSecondSrc =
                "search synth, filter\n" +
                "noise().write(o1)\n" +
                "noise(seed: 1).feedback(_id: \"hero\").feedback(_id: \"second\").write(o0)\n" +
                "render(o0)\n";

            RenderGraph heroBefore = DslCompiler.Compile(heroBeforeSrc, reg);
            RenderGraph heroAfterInsert = DslCompiler.Compile(heroAfterInsertSrc, reg);
            RenderGraph heroWithSecond = DslCompiler.Compile(heroWithSecondSrc, reg);

            string heroState = Expander.ElementStateKey("hero", "filter.feedback");
            string secondState = Expander.ElementStateKey("second", "filter.feedback");
            string heroTex = heroState + "__selfTex";
            string secondTex = secondState + "__selfTex";

            Pass heroMainBefore = heroBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == heroState && p.Inputs.ContainsKey("selfTex"));
            Pass heroCopyBefore = heroBefore.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == heroState && !p.Inputs.ContainsKey("selfTex"));
            Pass heroMainAfter = heroAfterInsert.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == heroState && p.Inputs.ContainsKey("selfTex"));
            Pass heroCopyAfter = heroAfterInsert.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == heroState && !p.Inputs.ContainsKey("selfTex"));
            Pass heroMainSecond = heroWithSecond.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == heroState && p.Inputs.ContainsKey("selfTex"));
            Pass heroCopySecond = heroWithSecond.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == heroState && !p.Inputs.ContainsKey("selfTex"));
            Pass otherMain = heroWithSecond.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == secondState && p.Inputs.ContainsKey("selfTex"));
            Pass otherCopy = heroWithSecond.Passes.Find(p => p.EffectKey == "filter.feedback" && p.StateId == secondState && !p.Inputs.ContainsKey("selfTex"));

            Check(heroMainBefore != null && heroCopyBefore != null
                && heroMainAfter != null && heroCopyAfter != null
                && heroMainSecond != null && heroCopySecond != null
                && otherMain != null && otherCopy != null,
                "labelled hero and distinct second feedback passes compile before and after inserting noise().write(o1)");
            if (heroMainBefore == null || heroCopyBefore == null
                || heroMainAfter == null || heroCopyAfter == null
                || heroMainSecond == null || heroCopySecond == null
                || otherMain == null || otherCopy == null)
                return;

            Check(heroMainBefore.NodeId != heroMainAfter.NodeId,
                "inserting noise().write(o1) shifts positional NodeId of hero feedback");
            Check(heroBefore.Textures.ContainsKey(heroTex)
                && heroAfterInsert.Textures.ContainsKey(heroTex)
                && heroWithSecond.Textures.ContainsKey(heroTex)
                && heroWithSecond.Textures.ContainsKey(secondTex)
                && heroTex != secondTex,
                "hero and distinct second feedback texture keys exist and remain distinct across leading chain insert");
            Check(heroMainBefore.Inputs["selfTex"] == heroTex
                && heroCopyBefore.Outputs.TryGetValue("fragColor", out string heroOutBefore) && heroOutBefore == heroTex
                && heroMainAfter.Inputs["selfTex"] == heroTex
                && heroCopyAfter.Outputs.TryGetValue("fragColor", out string heroOutAfter) && heroOutAfter == heroTex
                && heroMainSecond.Inputs["selfTex"] == heroTex
                && heroCopySecond.Outputs.TryGetValue("fragColor", out string heroOutSecond) && heroOutSecond == heroTex,
                "hero feedback selfTex read and write stay bound to id_hero@filter.feedback__selfTex after inserting noise().write(o1)");
            Check(otherMain.Inputs["selfTex"] == secondTex
                && otherCopy.Outputs.TryGetValue("fragColor", out string otherOut) && otherOut == secondTex
                && otherMain.Inputs["selfTex"] != heroTex,
                "distinct second label binds its own selfTex read and write separately from hero");
            Check(!TexturePoolability.ComputePoolable(heroBefore).Contains(heroTex)
                && !TexturePoolability.ComputePoolable(heroAfterInsert).Contains(heroTex)
                && !TexturePoolability.ComputePoolable(heroWithSecond).Contains(heroTex)
                && !TexturePoolability.ComputePoolable(heroWithSecond).Contains(secondTex),
                "hero and distinct second feedback textures stay non-poolable across leading chain insert");

            RenderGraph heroAfterLoaded = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(heroAfterInsert));
            RenderGraph heroWithSecondLoaded = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(heroWithSecond));
            Check(heroAfterLoaded.Textures.ContainsKey(heroTex)
                && heroAfterLoaded.Passes.Exists(p => p.EffectKey == "filter.feedback" && p.Inputs.TryGetValue("selfTex", out string t) && t == heroTex)
                && heroAfterLoaded.Passes.Exists(p => p.EffectKey == "filter.feedback" && p.Outputs.TryGetValue("fragColor", out string t) && t == heroTex)
                && heroWithSecondLoaded.Textures.ContainsKey(heroTex)
                && heroWithSecondLoaded.Textures.ContainsKey(secondTex)
                && heroWithSecondLoaded.Passes.Exists(p => p.EffectKey == "filter.feedback" && p.Inputs.TryGetValue("selfTex", out string t) && t == secondTex)
                && heroWithSecondLoaded.Passes.Exists(p => p.EffectKey == "filter.feedback" && p.Outputs.TryGetValue("fragColor", out string t) && t == secondTex),
                "normalized export preserves hero and second feedback reads and writes after inserting noise().write(o1)");
        }

        private static void TestSavedEffectLabelLocations()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            string aliasedReuseSrc =
                "search synth\n" +
                "seed 7\n" +
                "let a = noise(_id: \"k\")\n" +
                "let b = a\n" +
                "a().write(o1)\n" +
                "b().write(o0)\n" +
                "render(o0)\n";
            var aliasedVal = Validator.Validate(Parser.Parse(Lexer.Lex(aliasedReuseSrc), reg), reg);
            Diagnostic aliasedS011 = aliasedVal.Diagnostics.Find(d => d.Code == "S011");
            Check(aliasedVal.Diagnostics.Count == 1 && aliasedS011 != null && aliasedS011.Severity == DiagnosticSeverity.Error
                && !aliasedVal.Diagnostics.Exists(d => d.Code == "S010")
                && aliasedS011.Line == 3 && aliasedS011.Column == 20
                && aliasedS011.Location != null && aliasedS011.Location.Line == 3 && aliasedS011.Location.Column == 20,
                "aliased let reuse a()/b() reports S011 at 3:20 (got " + (aliasedS011 != null ? $"{aliasedS011.Code} {aliasedS011.Line}:{aliasedS011.Column}" : "none") + ")");

            string directReuseSrc =
                "search synth\n" +
                "seed 7\n" +
                "let a = noise(_id: \"k\")\n" +
                "a().write(o1)\n" +
                "a().write(o0)\n" +
                "render(o0)\n";
            var directVal = Validator.Validate(Parser.Parse(Lexer.Lex(directReuseSrc), reg), reg);
            Diagnostic directS011 = directVal.Diagnostics.Find(d => d.Code == "S011");
            Check(directVal.Diagnostics.Count == 1 && directS011 != null && directS011.Severity == DiagnosticSeverity.Error
                && !directVal.Diagnostics.Exists(d => d.Code == "S010")
                && directS011.Line == 3 && directS011.Column == 20
                && directS011.Location != null && directS011.Location.Line == 3 && directS011.Location.Column == 20,
                "direct let reuse a()/a() reports S011 at 3:20 (got " + (directS011 != null ? $"{directS011.Code} {directS011.Line}:{directS011.Column}" : "none") + ")");

            string singleBSrc =
                "search synth\n" +
                "seed 7\n" +
                "let a = noise(_id: \"k\")\n" +
                "let b = a\n" +
                "b().write(o0)\n" +
                "render(o0)\n";
            var singleBVal = Validator.Validate(Parser.Parse(Lexer.Lex(singleBSrc), reg), reg);
            Check(singleBVal.Diagnostics.Count == 0, "single aliased b() use validates with zero diagnostics");
            RenderGraph singleBGraph = DslCompiler.Compile(singleBSrc, reg);
            Pass singleBPass = singleBGraph.Passes.Find(p => p.EffectKey == "synth.noise");
            double actualSeed = singleBPass != null && singleBPass.Uniforms.TryGetValue("seed", out UniformValue uv) ? uv.Number : double.NaN;
            Check(singleBPass != null
                && singleBPass.StateId == Expander.ElementStateKey("k", "synth.noise")
                && Math.Abs(actualSeed - 28.0) <= 1e-12,
                "single aliased b() retains seed 28 and StateId id_k@synth.noise (got seed " + actualSeed + ")");
        }

        private static void TestSavedBareNoiseName()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            var cases = new (string name, string src, double expectedSeed, double expectedOctaves, double expectedScaleX)[]
            {
                ("saved bare noise name via let a = noise; let d = a(); d().write(o0)",
                    "search synth\nseed 7\nlet a = noise\nlet d = a()\nd().write(o0)\nrender(o0)\n",
                    50.0, 2.0, 75.0),
                ("saved bare noise partial application preserves stored and call-site kwargs",
                    "search synth\nseed 7\nlet a = noise\nlet d = a(octaves: 4)\nd(scaleX: 40).write(o0)\nrender(o0)\n",
                    50.0, 4.0, 40.0),
                ("chained saved bare noise alias let a = noise; let b = a; let d = b()",
                    "search synth\nseed 7\nlet a = noise\nlet b = a\nlet d = b()\nd().write(o0)\nrender(o0)\n",
                    50.0, 2.0, 75.0),
                ("ordinary derived partial let a = noise(octaves: 3); let d = a(); d(scaleX: 40)",
                    "search synth\nseed 7\nlet a = noise(octaves: 3)\nlet d = a()\nd(scaleX: 40).write(o0)\nrender(o0)\n",
                    50.0, 3.0, 40.0),
                ("direct call of saved bare noise alias let a = noise; a().write(o0)",
                    "search synth\nseed 7\nlet a = noise\na().write(o0)\nrender(o0)\n",
                    8.0, 2.0, 75.0),
            };

            foreach (var c in cases)
            {
                var val = Validator.Validate(Parser.Parse(Lexer.Lex(c.src), reg), reg);
                string diagSummary = val.Diagnostics.Count == 0
                    ? "none"
                    : string.Join("; ", val.Diagnostics.ConvertAll(d => $"{d.Code} {d.Line}:{d.Column} {d.Message}"));
                Check(val.Diagnostics.Count == 0, c.name + " validates with 0 diagnostics (got " + diagSummary + ")");
                RenderGraph graph = DslCompiler.Compile(c.src, reg);
                Pass noisePass = graph.Passes.Find(p => p.EffectKey == "synth.noise");
                double actualSeed = noisePass != null && noisePass.Uniforms.TryGetValue("seed", out UniformValue sUv) ? sUv.Number : double.NaN;
                double actualOctaves = noisePass != null && noisePass.Uniforms.TryGetValue("octaves", out UniformValue oUv) ? oUv.Number : double.NaN;
                double actualScaleX = noisePass != null && noisePass.Uniforms.TryGetValue("scaleX", out UniformValue xUv) ? xUv.Number : double.NaN;
                Check(noisePass != null
                    && Math.Abs(actualSeed - c.expectedSeed) <= 1e-12
                    && Math.Abs(actualOctaves - c.expectedOctaves) <= 1e-12
                    && Math.Abs(actualScaleX - c.expectedScaleX) <= 1e-12,
                    c.name + " resolves synth.noise with seed=" + c.expectedSeed + " octaves=" + c.expectedOctaves + " scaleX=" + c.expectedScaleX +
                    " (got pass=" + (noisePass != null ? noisePass.EffectKey : "null") + " seed=" + actualSeed + " octaves=" + actualOctaves + " scaleX=" + actualScaleX + ")");
            }
        }

        private static void TestCapturedArgumentRebind()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            string rebindSrc =
                "search synth, mixer\n" +
                "seed 7\n" +
                "let c = noise()\n" +
                "let c = blendMode(blendTex: c())\n" +
                "noise().c().noise().write(o0)\n" +
                "render(o0)\n";
            var rebindVal = Validator.Validate(Parser.Parse(Lexer.Lex(rebindSrc), reg), reg);
            Check(rebindVal.Diagnostics.Count == 0,
                "rebound let c capturing prior c() validates with 0 diagnostics");
            RenderGraph rebindGraph = DslCompiler.Compile(rebindSrc, reg);
            var rebindNoises = rebindGraph.Passes.FindAll(p => p.EffectKey == "synth.noise");
            Pass rebindBlend = rebindGraph.Passes.Find(p => p.EffectKey == "mixer.blendMode");
            Check(rebindNoises.Count == 3 && rebindBlend != null,
                "rebound let c graph compiles 3 synth.noise passes and mixer.blendMode (got " + rebindNoises.Count + ")");
            if (rebindNoises.Count == 3 && rebindBlend != null)
            {
                double s0 = rebindNoises[0].Uniforms.TryGetValue("seed", out UniformValue u0) ? u0.Number : double.NaN;
                double s1 = rebindNoises[1].Uniforms.TryGetValue("seed", out UniformValue u1) ? u1.Number : double.NaN;
                double s2 = rebindNoises[2].Uniforms.TryGetValue("seed", out UniformValue u2) ? u2.Number : double.NaN;
                string capturedOut = rebindNoises[1].Outputs.TryGetValue("fragColor", out string co) ? co : null;
                Check(Math.Abs(s0 - 22.0) <= 1e-12 && Math.Abs(s1 - 83.0) <= 1e-12 && Math.Abs(s2 - 61.0) <= 1e-12,
                    "rebound let c keeps captured noise seed 83 with outer seeds 22, 61 (got " + s0 + ", " + s1 + ", " + s2 + ")");
                Check(!string.IsNullOrEmpty(capturedOut)
                    && rebindBlend.Inputs.TryGetValue("tex", out string blendIn) && blendIn == capturedOut,
                    "rebound let c wires captured noise (seed 83) into blendMode tex input");
            }

            string controlSrc =
                "search synth, mixer\n" +
                "seed 7\n" +
                "let a = noise()\n" +
                "let c = blendMode(blendTex: a())\n" +
                "let a = a()\n" +
                "a(_id: \"z\").c().write(o0)\n" +
                "render(o0)\n";
            var controlVal = Validator.Validate(Parser.Parse(Lexer.Lex(controlSrc), reg), reg);
            Check(controlVal.Diagnostics.Count == 0,
                "rebound let a control validates with 0 diagnostics");
            RenderGraph controlGraph = DslCompiler.Compile(controlSrc, reg);
            var controlNoises = controlGraph.Passes.FindAll(p => p.EffectKey == "synth.noise");
            Pass controlBlend = controlGraph.Passes.Find(p => p.EffectKey == "mixer.blendMode");
            Check(controlNoises.Count == 2 && controlBlend != null,
                "rebound let a control compiles 2 synth.noise passes and mixer.blendMode (got " + controlNoises.Count + ")");
            if (controlNoises.Count == 2 && controlBlend != null)
            {
                double outerSeed = controlNoises[0].Uniforms.TryGetValue("seed", out UniformValue u0) ? u0.Number : double.NaN;
                double capturedSeed = controlNoises[1].Uniforms.TryGetValue("seed", out UniformValue u1) ? u1.Number : double.NaN;
                string capturedOut = controlNoises[1].Outputs.TryGetValue("fragColor", out string co) ? co : null;
                Check(controlNoises[0].StateId == Expander.ElementStateKey("z", "synth.noise")
                    && Math.Abs(outerSeed - 84.0) <= 1e-12
                    && Math.Abs(capturedSeed - 96.0) <= 1e-12,
                    "rebound let a control keeps captured noise seed 96 inside c and outer a(_id: \"z\") seed 84 (got outer=" + outerSeed + ", captured=" + capturedSeed + ")");
                Check(!string.IsNullOrEmpty(capturedOut)
                    && controlBlend.Inputs.TryGetValue("tex", out string blendIn) && blendIn == capturedOut,
                    "rebound let a control wires captured noise (seed 96) into blendMode tex input");
            }
        }

        private static void TestCopiedHeldCallAfterRebind()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            string rebindSrc =
                "search synth\n" +
                "seed 7\n" +
                "let a = noise().noise()\n" +
                "let c = a()\n" +
                "let a = noise()\n" +
                "let d = c\n" +
                "d().write(o0)\n" +
                "render(o0)\n";
            var rebindVal = Validator.Validate(Parser.Parse(Lexer.Lex(rebindSrc), reg), reg);
            string rebindDiags = rebindVal.Diagnostics.Count == 0
                ? "none"
                : string.Join("; ", rebindVal.Diagnostics.ConvertAll(d => $"{d.Code} {d.Line}:{d.Column} {d.Message}"));
            Check(rebindVal.Diagnostics.Count == 0,
                "copied held call after rebinding source validates with 0 diagnostics (got " + rebindDiags + ")");
            RenderGraph rebindGraph = DslCompiler.Compile(rebindSrc, reg);
            var noisePasses = rebindGraph.Passes.FindAll(p => p.EffectKey == "synth.noise");
            double actualSeed = noisePasses.Count == 1 && noisePasses[0].Uniforms.TryGetValue("seed", out UniformValue uv) ? uv.Number : double.NaN;
            Check(noisePasses.Count == 1 && Math.Abs(actualSeed - 60.0) <= 1e-12,
                "copied held call after rebinding source compiles 1 synth.noise with seed 60 (got count=" + noisePasses.Count + ", seed=" + actualSeed + ")");

            // Negative controls: without rebinding `a`, calling `a()` on a saved chain remains an S001 error.
            foreach (var neg in new (string label, string src)[]
            {
                ("saved chain copied via let d = c without rebind",
                    "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nlet d = c\nd().write(o0)\nrender(o0)\n"),
                ("saved chain called via c() without rebind",
                    "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nc().write(o0)\nrender(o0)\n"),
                ("saved chain called directly via a() without rebind",
                    "search synth\nseed 7\nlet a = noise().noise()\na().write(o0)\nrender(o0)\n")
            })
            {
                var negVal = Validator.Validate(Parser.Parse(Lexer.Lex(neg.src), reg), reg);
                Check(negVal.Diagnostics.Exists(d => d.Code == "S001" && d.Severity == DiagnosticSeverity.Error),
                    neg.label + " reports S001 error");
            }
        }

        private static void TestPerlinExportDefaults()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            OpSpec perlinSpec = reg.GetOp("synth.perlin");
            ParamDef scaleDef = perlinSpec?.Args.Find(a => a.Name == "scale");
            ParamDef octavesDef = perlinSpec?.Args.Find(a => a.Name == "octaves");
            Check(perlinSpec != null && scaleDef?.Default != null && octavesDef?.Default != null,
                "bundled synth.perlin definition exposes scale and octaves defaults");
            if (perlinSpec == null || scaleDef?.Default == null || octavesDef?.Default == null) return;

            double defScale = scaleDef.Default.AsNumber;
            double defOctaves = octavesDef.Default.AsNumber;
            Check(Math.Abs(defScale - 25.0) <= 1e-12 && Math.Abs(defOctaves - 1.0) <= 1e-12,
                "bundled synth/perlin.json registers scale=25, octaves=1 (got " + defScale + "/" + defOctaves + ")");

            void AssertPerlin(EffectRegistry targetReg, string label, string callExpr, double expectedScale, double expectedOctaves)
            {
                string src = "search synth\n" + callExpr + ".write(o0)\nrender(o0)\n";
                var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), targetReg), targetReg);
                Check(val.Diagnostics.Count == 0, label + " validates with 0 diagnostics");
                RenderGraph graph = DslCompiler.Compile(src, targetReg);
                RenderGraph loaded = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(graph));
                foreach (var pair in new (string tag, RenderGraph g)[] { ("compiled", graph), ("exported", loaded) })
                {
                    Pass p = pair.g.Passes.Find(pass => pass.EffectKey == "synth.perlin");
                    double s = p != null && p.Uniforms.TryGetValue("scale", out UniformValue su) ? su.Number : double.NaN;
                    double o = p != null && p.Uniforms.TryGetValue("octaves", out UniformValue ou) ? ou.Number : double.NaN;
                    Check(p != null && Math.Abs(s - expectedScale) <= 1e-12 && Math.Abs(o - expectedOctaves) <= 1e-12,
                        label + " (" + pair.tag + ") expected scale=" + expectedScale + " octaves=" + expectedOctaves + " (got " + s + "/" + o + ")");
                }
            }

            // Bundled synth/perlin.json currently registers 25/1 defaults.
            AssertPerlin(reg, "bundled perlin() omitted matches registered definition", "perlin()", defScale, defOctaves);
            AssertPerlin(reg, "bundled perlin(scale: 25, octaves: 1) explicit", "perlin(scale: 25, octaves: 1)", 25.0, 1.0);
            AssertPerlin(reg, "bundled perlin(scale: 75, octaves: 2) explicit", "perlin(scale: 75, octaves: 2)", 75.0, 2.0);
            AssertPerlin(reg, "bundled perlin(scale: 60) leaves octaves omitted", "perlin(scale: 60)", 60.0, defOctaves);
            AssertPerlin(reg, "bundled perlin(octaves: 4) leaves scale omitted", "perlin(octaves: 4)", defScale, 4.0);

            // In-memory 75/2 definition verifies omitted arguments follow the registered definition dynamically.
            var reg75 = new EffectRegistry();
            reg75.Register(JsonValue.Parse(
                "{\"name\":\"Perlin\",\"namespace\":\"synth\",\"func\":\"perlin\",\"starter\":true," +
                "\"globals\":{\"scale\":{\"type\":\"float\",\"default\":75,\"uniform\":\"scale\",\"min\":0,\"max\":100}," +
                "\"octaves\":{\"type\":\"int\",\"default\":2,\"uniform\":\"octaves\",\"min\":1,\"max\":6}}," +
                "\"passes\":[{\"name\":\"main\",\"program\":\"perlin\",\"inputs\":{},\"outputs\":{\"color\":\"outputTex\"}}],\"textures\":{}}"));
            AssertPerlin(reg75, "registered 75/2 perlin() omitted inherits 75/2", "perlin()", 75.0, 2.0);
            AssertPerlin(reg75, "registered 75/2 perlin(scale: 25, octaves: 1) explicit", "perlin(scale: 25, octaves: 1)", 25.0, 1.0);
            AssertPerlin(reg75, "registered 75/2 perlin(scale: 60) leaves octaves omitted", "perlin(scale: 60)", 60.0, 2.0);
            AssertPerlin(reg75, "registered 75/2 perlin(octaves: 4) leaves scale omitted", "perlin(octaves: 4)", 75.0, 4.0);
        }

        private static void TestBareRebindAndRandomLetMarks()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            void AssertSingleNoiseSeed(string label, string src, double expectedSeed)
            {
                var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                Check(val.Diagnostics.Count == 0, label + " validates with 0 diagnostics");
                RenderGraph graph = DslCompiler.Compile(src, reg);
                var noises = graph.Passes.FindAll(p => p.EffectKey == "synth.noise");
                double seed = noises.Count == 1 && noises[0].Uniforms.TryGetValue("seed", out UniformValue u) ? u.Number : double.NaN;
                Check(noises.Count == 1 && Math.Abs(seed - expectedSeed) <= 1e-12,
                    label + " expected seed " + expectedSeed + " (got count=" + noises.Count + ", seed=" + seed + ")");
            }

            // 1. Bare effect replacement (`let a = noise`) preserves the held call's let marks (seed 32),
            //    distinct from called replacement (`let a = noise()`, seed 60).
            AssertSingleNoiseSeed("bare effect replacement on copied held call",
                "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nlet a = noise\nlet d = c\nd().write(o0)\nrender(o0)\n",
                32.0);
            AssertSingleNoiseSeed("bare effect replacement copied twice preserves held marks",
                "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nlet a = noise\nlet d = c\nlet e = d\ne().write(o0)\nrender(o0)\n",
                32.0);
            AssertSingleNoiseSeed("called effect replacement on copied held call contrast",
                "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nlet a = noise()\nlet d = c\nd().write(o0)\nrender(o0)\n",
                60.0);
            AssertSingleNoiseSeed("direct bare effect alias in let",
                "search synth\nseed 7\nlet a = noise\nlet c = a()\nc().write(o0)\nrender(o0)\n",
                83.0);

            // Negative controls: calling `c()` directly or via `let d = c()` after bare rebind still fails with S001.
            foreach (var neg in new (string label, string src)[]
            {
                ("bare rebind called via c() without copying let",
                    "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nlet a = noise\nc().write(o0)\nrender(o0)\n"),
                ("bare rebind called via let d = c()",
                    "search synth\nseed 7\nlet a = noise().noise()\nlet c = a()\nlet a = noise\nlet d = c()\nd().write(o0)\nrender(o0)\n")
            })
            {
                var negVal = Validator.Validate(Parser.Parse(Lexer.Lex(neg.src), reg), reg);
                Check(negVal.Diagnostics.Exists(d => d.Code == "S001" && d.Severity == DiagnosticSeverity.Error),
                    neg.label + " reports S001 error");
            }

            // 2. Random calls held by a let are value lets, not effect lets, so a later `let d = noise()`
            //    keeps the first effect-let key (seed 50), whereas a prior effect let bumps it (seed 47).
            AssertSingleNoiseSeed("let d = rand(1, 5) before let d = noise()",
                "search synth\nseed 7\nlet d = rand(1, 5)\nlet d = noise()\nd().write(o0)\nrender(o0)\n",
                50.0);
            AssertSingleNoiseSeed("let d = randInt(1, 5) before let d = noise()",
                "search synth\nseed 7\nlet d = randInt(1, 5)\nlet d = noise()\nd().write(o0)\nrender(o0)\n",
                50.0);
            AssertSingleNoiseSeed("let d = pick(1, 2) before let d = noise()",
                "search synth\nseed 7\nlet d = pick(1, 2)\nlet d = noise()\nd().write(o0)\nrender(o0)\n",
                50.0);
            AssertSingleNoiseSeed("let d = chance(0.5) before let d = noise()",
                "search synth\nseed 7\nlet d = chance(0.5)\nlet d = noise()\nd().write(o0)\nrender(o0)\n",
                50.0);
            AssertSingleNoiseSeed("let d = randColor() before let d = noise()",
                "search synth\nseed 7\nlet d = randColor()\nlet d = noise()\nd().write(o0)\nrender(o0)\n",
                50.0);
            AssertSingleNoiseSeed("two effect lets with same name bump effect-let count",
                "search synth\nseed 7\nlet d = noise()\nlet d = noise()\nd().write(o0)\nrender(o0)\n",
                47.0);
        }

        private static void TestVolumeToInlineSolidTransition()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            // 1. Direct real volume -> inline solid output: no inherited texture on solid,
            //    opaque green (#00ff00, alpha 1), and write blit reads solid's output into global_o0.
            string directSolidSrc =
                "search synth, synth3d\n" +
                "noise3d(volumeSize: x16).solid(color: #00ff00).write(o0)\n" +
                "render(o0)\n";
            var directSolidVal = Validator.Validate(Parser.Parse(Lexer.Lex(directSolidSrc), reg), reg);
            Check(directSolidVal.Diagnostics.Count == 0, "volume->inline solid validates with 0 diagnostics");
            Check(directSolidVal.Plans.Count == 1 && directSolidVal.Plans[0].Chain.Count >= 2 && directSolidVal.Plans[0].Chain[1].InlineStarter,
                "solid after noise3d is marked InlineStarter");
            RenderGraph directSolidGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(directSolidSrc, reg)));
            Pass solidPass = directSolidGraph.Passes.Find(p => p.EffectKey == "synth.solid");
            Check(solidPass != null && solidPass.Inputs.Count == 0, "inline solid after noise3d inherits no input texture");
            IReadOnlyList<double> solidColor = solidPass != null && solidPass.Uniforms.TryGetValue("color", out UniformValue sc) ? sc.NumberArray : null;
            double solidAlpha = solidPass != null && solidPass.Uniforms.TryGetValue("alpha", out UniformValue sa) ? sa.Number : double.NaN;
            Check(solidColor != null && solidColor.Count >= 3 &&
                  Math.Abs(solidColor[0] - 0.0) <= 1e-12 &&
                  Math.Abs(solidColor[1] - 1.0) <= 1e-12 &&
                  Math.Abs(solidColor[2] - 0.0) <= 1e-12 &&
                  (solidColor.Count < 4 || Math.Abs(solidColor[3] - 1.0) <= 1e-12) &&
                  Math.Abs(solidAlpha - 1.0) <= 1e-12,
                "inline solid after noise3d compiles opaque green #00ff00 alpha=1");
            string solidOut = solidPass != null && solidPass.Outputs.TryGetValue("color", out string so) ? so : null;
            Pass writeBlit = directSolidGraph.Passes.Find(p => p.Outputs.TryGetValue("color", out string o) && o == "global_o0");
            Check(solidOut != null && writeBlit != null && writeBlit.Inputs.TryGetValue("src", out string blitSrc) && blitSrc == solidOut,
                "final write blit reads inline solid output into global_o0");

            // 2. Inline solid clears stale upstream 3D channel before a downstream render3d().
            string clearedVolSrc =
                "search synth, synth3d, render\n" +
                "noise3d(volumeSize: x16).solid(color: #00ff00).render3d().write(o0)\n" +
                "render(o0)\n";
            var clearedVolVal = Validator.Validate(Parser.Parse(Lexer.Lex(clearedVolSrc), reg), reg);
            Check(clearedVolVal.Diagnostics.Count == 0, "noise3d().solid().render3d() validates with 0 diagnostics");
            RenderGraph clearedVolGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(clearedVolSrc, reg)));
            Pass clearedRender3d = clearedVolGraph.Passes.Find(p => p.EffectKey == "render.render3d");
            string clearedVolIn = clearedRender3d != null && clearedRender3d.Inputs.TryGetValue("volumeCache", out string cvi) ? cvi : null;
            double clearedVolSize = clearedRender3d != null && clearedRender3d.Uniforms.TryGetValue("volumeSize", out UniformValue cvs) ? cvs.Number : double.NaN;
            Check(clearedRender3d != null && clearedVolIn == "inputTex3d",
                "render3d after inline solid falls back to inputTex3d instead of stale node_0_volumeCache (got " + clearedVolIn + ")");
            Check(clearedRender3d != null && !clearedRender3d.InheritsVolumeSize && Math.Abs(clearedVolSize - 64.0) <= 1e-12,
                "render3d after inline solid resets to default volumeSize=64 without inheritsVolumeSize (got inherits=" +
                (clearedRender3d != null && clearedRender3d.InheritsVolumeSize) + ", volumeSize=" + clearedVolSize + ")");

            // 3. Direct volume pass-through control: without inline solid, render3d() still receives node_0_volumeCache and volumeSize=16.
            string directVolSrc =
                "search synth3d, render\n" +
                "noise3d(volumeSize: x16).render3d().write(o0)\n" +
                "render(o0)\n";
            var directVolVal = Validator.Validate(Parser.Parse(Lexer.Lex(directVolSrc), reg), reg);
            Check(directVolVal.Diagnostics.Count == 0, "direct noise3d().render3d() validates with 0 diagnostics");
            RenderGraph directVolGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(directVolSrc, reg)));
            Pass directRender3d = directVolGraph.Passes.Find(p => p.EffectKey == "render.render3d");
            string directVolIn = directRender3d != null && directRender3d.Inputs.TryGetValue("volumeCache", out string dvi) ? dvi : null;
            double directVolSize = directRender3d != null && directRender3d.Uniforms.TryGetValue("volumeSize", out UniformValue dvs) ? dvs.Number : double.NaN;
            Check(directRender3d != null && directVolIn == "node_0_volumeCache" &&
                  directRender3d.InheritsVolumeSize && Math.Abs(directVolSize - 16.0) <= 1e-12,
                "direct noise3d().render3d() preserves node_0_volumeCache and volumeSize=16 (got in=" + directVolIn + ", size=" + directVolSize + ")");

            // 4. Inline solid also clears stale upstream particle pipeline state before downstream pointsRender(),
            //    contrasted against direct pass-through preserving x64 and global_xyz_node_1.
            string clearedPtsSrc =
                "search synth, render, points\n" +
                "solid().pointsEmit(stateSize: x64).solid().pointsRender().write(o0)\n" +
                "render(o0)\n";
            RenderGraph clearedPtsGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(clearedPtsSrc, reg)));
            var ptsRenderPasses = clearedPtsGraph.Passes.FindAll(p => p.EffectKey == "render.pointsRender");
            Check(ptsRenderPasses.Count > 0 &&
                  ptsRenderPasses.TrueForAll(p => !p.InheritsStateSize &&
                      p.Uniforms.TryGetValue("stateSize", out UniformValue ss) && Math.Abs(ss.Number - 256.0) <= 1e-12 &&
                      (!p.Inputs.TryGetValue("xyzTex", out string xt) || xt != "global_xyz_node_1")),
                "pointsRender after inline solid does not inherit stale emitter pipeline state");

            string clearedNoisePtsSrc =
                "search synth, points, render\n" +
                "noise().pointsEmit(stateSize: x64).solid().pointsRender().write(o0)\n" +
                "render(o0)\n";
            var clearedNoisePtsVal = Validator.Validate(Parser.Parse(Lexer.Lex(clearedNoisePtsSrc), reg), reg);
            Check(clearedNoisePtsVal.Diagnostics.Count == 0, "noise().pointsEmit(x64).solid().pointsRender() validates with 0 diagnostics");
            RenderGraph clearedNoisePtsGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(clearedNoisePtsSrc, reg)));
            var clearedNoisePtsRender = clearedNoisePtsGraph.Passes.FindAll(p => p.EffectKey == "render.pointsRender" && p.Inputs.ContainsKey("xyzTex"));
            Check(clearedNoisePtsRender.Count > 0 &&
                  clearedNoisePtsRender.TrueForAll(p => !p.InheritsStateSize &&
                      p.Uniforms.TryGetValue("stateSize", out UniformValue ss) && Math.Abs(ss.Number - 256.0) <= 1e-12 &&
                      p.Inputs.TryGetValue("xyzTex", out string xt) && xt == "global_xyz_chain_0" && xt != "global_xyz_node_1"),
                "noise().pointsEmit(x64).solid().pointsRender() resets stateSize=256 and xyzTex=global_xyz_chain_0");

            string directNoisePtsSrc =
                "search synth, points, render\n" +
                "noise().pointsEmit(stateSize: x64).pointsRender().write(o0)\n" +
                "render(o0)\n";
            var directNoisePtsVal = Validator.Validate(Parser.Parse(Lexer.Lex(directNoisePtsSrc), reg), reg);
            Check(directNoisePtsVal.Diagnostics.Count == 0, "direct noise().pointsEmit(x64).pointsRender() validates with 0 diagnostics");
            RenderGraph directNoisePtsGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(directNoisePtsSrc, reg)));
            var directNoisePtsRender = directNoisePtsGraph.Passes.FindAll(p => p.EffectKey == "render.pointsRender" && p.Inputs.ContainsKey("xyzTex"));
            Check(directNoisePtsRender.Count > 0 &&
                  directNoisePtsRender.TrueForAll(p => p.InheritsStateSize &&
                      p.Uniforms.TryGetValue("stateSize", out UniformValue ss) && Math.Abs(ss.Number - 64.0) <= 1e-12 &&
                      p.Inputs.TryGetValue("xyzTex", out string xt) && xt == "global_xyz_node_1"),
                "direct noise().pointsEmit(x64).pointsRender() preserves inheritsStateSize, stateSize=64, and xyzTex=global_xyz_node_1");

            // 5. Inline solid clears stale upstream analytical geometry before renderLandscape3d(),
            //    while direct volume pass-through preserves node_0_geoBuffer.
            string clearedGeoSrc =
                "search synth, synth3d, render\n" +
                "noise3d(volumeSize: x16).solid().renderLandscape3d().write(o0)\n" +
                "render(o0)\n";
            var clearedGeoVal = Validator.Validate(Parser.Parse(Lexer.Lex(clearedGeoSrc), reg), reg);
            Check(clearedGeoVal.Diagnostics.Count == 0, "noise3d().solid().renderLandscape3d() validates with 0 diagnostics");
            RenderGraph clearedGeoGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(clearedGeoSrc, reg)));
            Pass clearedLandscape = clearedGeoGraph.Passes.Find(p => p.EffectKey == "render.renderLandscape3d");
            string clearedGeoIn = clearedLandscape != null && clearedLandscape.Inputs.TryGetValue("analyticalGeo", out string cgi) ? cgi : null;
            string clearedLandVolIn = clearedLandscape != null && clearedLandscape.Inputs.TryGetValue("volumeCache", out string clvi) ? clvi : null;
            Check(clearedLandscape != null && clearedGeoIn == "inputGeo" && clearedLandVolIn == "inputTex3d",
                "renderLandscape3d after inline solid binds analyticalGeo=inputGeo and volumeCache=inputTex3d (got geo=" + clearedGeoIn + ", vol=" + clearedLandVolIn + ")");

            string directGeoSrc =
                "search synth3d, render\n" +
                "noise3d(volumeSize: x16).renderLandscape3d().write(o0)\n" +
                "render(o0)\n";
            var directGeoVal = Validator.Validate(Parser.Parse(Lexer.Lex(directGeoSrc), reg), reg);
            Check(directGeoVal.Diagnostics.Count == 0, "direct noise3d().renderLandscape3d() validates with 0 diagnostics");
            RenderGraph directGeoGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(directGeoSrc, reg)));
            Pass directLandscape = directGeoGraph.Passes.Find(p => p.EffectKey == "render.renderLandscape3d");
            string directGeoIn = directLandscape != null && directLandscape.Inputs.TryGetValue("analyticalGeo", out string dgi) ? dgi : null;
            Check(directLandscape != null && directGeoIn == "node_0_geoBuffer",
                "direct noise3d().renderLandscape3d() preserves analyticalGeo=node_0_geoBuffer (got " + directGeoIn + ")");
        }

        private static void TestInlineStarterParticleAndConsumerChannels()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            // 1. Labelled emitter (_id: "emit") particle channels (xyz, vel, rgba, stateSize) are
            //    cleared across an inline solid before downstream life() and pointsRender(),
            //    while direct pass-through preserves global_{xyz,vel,rgba}_id_emit@render.pointsEmit.
            string clearedEmitSrc =
                "search synth, points, render\n" +
                "solid().pointsEmit(_id: \"emit\", stateSize: x64).solid().life().pointsRender().write(o0)\n" +
                "render(o0)\n";
            var clearedEmitVal = Validator.Validate(Parser.Parse(Lexer.Lex(clearedEmitSrc), reg), reg);
            Check(clearedEmitVal.Diagnostics.Count == 0, "labelled pointsEmit->solid->life->pointsRender validates with 0 diagnostics");
            RenderGraph clearedEmitGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(clearedEmitSrc, reg)));
            Pass clearedLifeSim = clearedEmitGraph.Passes.Find(p => p.EffectKey == "points.life" && p.Inputs.ContainsKey("velTex"));
            Check(clearedLifeSim != null &&
                  clearedLifeSim.Inputs.TryGetValue("xyzTex", out string clXyz) && clXyz == "global_xyz_chain_0" &&
                  clearedLifeSim.Inputs.TryGetValue("velTex", out string clVel) && clVel == "global_vel_chain_0" &&
                  clearedLifeSim.Inputs.TryGetValue("rgbaTex", out string clRgba) && clRgba == "global_rgba_chain_0" &&
                  !clearedLifeSim.InheritsStateSize &&
                  clearedLifeSim.Uniforms.TryGetValue("stateSize", out UniformValue clSs) && Math.Abs(clSs.Number - 256.0) <= 1e-12,
                "life() after inline solid resets xyz/vel/rgba to chain_0 and stateSize=256 instead of labelled emitter");

            string directEmitSrc =
                "search synth, points, render\n" +
                "seed 7\n" +
                "noise().pointsEmit(_id: \"emit\").life().pointsRender().write(o0)\n" +
                "render(o0)\n";
            var directEmitVal = Validator.Validate(Parser.Parse(Lexer.Lex(directEmitSrc), reg), reg);
            Check(directEmitVal.Diagnostics.Count == 0, "direct labelled pointsEmit->life->pointsRender validates with 0 diagnostics");
            RenderGraph directEmitGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(directEmitSrc, reg)));
            const string emitScope = "id_emit@render.pointsEmit";
            Pass directLifeSim = directEmitGraph.Passes.Find(p => p.EffectKey == "points.life" && p.Inputs.ContainsKey("velTex"));
            Check(directLifeSim != null &&
                  directLifeSim.Inputs.TryGetValue("xyzTex", out string dlXyz) && dlXyz == "global_xyz_" + emitScope &&
                  directLifeSim.Inputs.TryGetValue("velTex", out string dlVel) && dlVel == "global_vel_" + emitScope &&
                  directLifeSim.Inputs.TryGetValue("rgbaTex", out string dlRgba) && dlRgba == "global_rgba_" + emitScope,
                "direct labelled pointsEmit preserves global_{xyz,vel,rgba}_id_emit@render.pointsEmit into life()");

            // 2. Forwarded emitter heightTex / fieldActive do not leak past an inline solid into downstream flow().
            string clearedFlowSrc =
                "search synth, points, render\n" +
                "noise().write(o1)\n" +
                "solid().pointsEmit(stateSize: x64, heightTex: o1).solid().flow().pointsRender().write(o0)\n" +
                "render(o0)\n";
            var clearedFlowVal = Validator.Validate(Parser.Parse(Lexer.Lex(clearedFlowSrc), reg), reg);
            Check(clearedFlowVal.Diagnostics.Count == 0, "pointsEmit(heightTex: o1)->solid->flow validates with 0 diagnostics");
            RenderGraph clearedFlowGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(clearedFlowSrc, reg)));
            Pass clearedFlowPass = clearedFlowGraph.Passes.Find(p => p.EffectKey == "points.flow" && p.Inputs.ContainsKey("velTex"));
            Check(clearedFlowPass != null &&
                  clearedFlowPass.Inputs.TryGetValue("heightTex", out string cfH) && cfH == "none" &&
                  clearedFlowPass.Inputs.TryGetValue("velTex", out string cfVel) && cfVel == "global_vel_chain_1" &&
                  clearedFlowPass.Uniforms.TryGetValue("fieldActive", out UniformValue cfFa) && Math.Abs(cfFa.Number - 0.0) <= 1e-12 &&
                  clearedFlowPass.Uniforms.TryGetValue("stateSize", out UniformValue cfSs) && Math.Abs(cfSs.Number - 256.0) <= 1e-12,
                "flow() after inline solid drops forwarded heightTex/fieldActive and stale emitter velTex");

            // 3. Real bundled inline volume consumer (cellularAutomata3d) binds upstream volume to seedTex
            //    and establishes its own volume/geo output without inheriting upstream volumeSize.
            string inlineCa3dSrc =
                "search synth3d, render\n" +
                "noise3d(volumeSize: x16).cellularAutomata3d().renderLandscape3d().write(o0)\n" +
                "render(o0)\n";
            var inlineCa3dVal = Validator.Validate(Parser.Parse(Lexer.Lex(inlineCa3dSrc), reg), reg);
            Check(inlineCa3dVal.Diagnostics.Count == 0, "noise3d->cellularAutomata3d->renderLandscape3d validates with 0 diagnostics");
            RenderGraph inlineCa3dGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(inlineCa3dSrc, reg)));
            Pass ca3dPass = inlineCa3dGraph.Passes.Find(p => p.EffectKey == "synth3d.cellularAutomata3d");
            Pass ca3dLand = inlineCa3dGraph.Passes.Find(p => p.EffectKey == "render.renderLandscape3d");
            Check(ca3dPass != null &&
                  ca3dPass.Inputs.TryGetValue("seedTex", out string caSeed) && caSeed == "node_0_volumeCache" &&
                  ca3dPass.Uniforms.TryGetValue("volumeSize", out UniformValue caVs) && Math.Abs(caVs.Number - 32.0) <= 1e-12,
                "inline cellularAutomata3d binds upstream volume to seedTex and keeps its own default volumeSize=32");
            Check(ca3dLand != null &&
                  ca3dLand.Inputs.TryGetValue("volumeCache", out string caVol) && caVol == "global_ca_state_chain_0" &&
                  ca3dLand.Inputs.TryGetValue("analyticalGeo", out string caGeo) && caGeo == "node_1_geoBuffer",
                "renderLandscape3d after inline cellularAutomata3d reads global_ca_state_chain_0 and node_1_geoBuffer");

            // 4. Real bundled inline 2D->3D starter (heightmap3d) binds upstream 2D surface to first unset
            //    surface global without overriding an authored heightTex argument.
            string hmDefaultSrc =
                "search synth, synth3d, render\n" +
                "noise().heightmap3d(volumeSize: x16).render3d().write(o0)\n" +
                "render(o0)\n";
            RenderGraph hmDefaultGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(hmDefaultSrc, reg)));
            Pass hmDefaultPass = hmDefaultGraph.Passes.Find(p => p.EffectKey == "synth3d.heightmap3d");
            Check(hmDefaultPass != null &&
                  hmDefaultPass.Inputs.TryGetValue("heightTex", out string hmH) && hmH == "node_0_out" &&
                  hmDefaultPass.Inputs.TryGetValue("tex", out string hmC) && hmC == "none",
                "inline heightmap3d binds upstream 2D output to unset heightTex and leaves tex=none");

            string hmAuthoredSrc =
                "search synth, synth3d, render\n" +
                "solid().write(o1)\n" +
                "noise().heightmap3d(heightTex: o1, volumeSize: x16).render3d().write(o0)\n" +
                "render(o0)\n";
            RenderGraph hmAuthoredGraph = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(DslCompiler.Compile(hmAuthoredSrc, reg)));
            Pass hmAuthoredPass = hmAuthoredGraph.Passes.Find(p => p.EffectKey == "synth3d.heightmap3d");
            Check(hmAuthoredPass != null &&
                  hmAuthoredPass.Inputs.TryGetValue("heightTex", out string hmaH) && hmaH == "global_o1" &&
                  hmAuthoredPass.Inputs.TryGetValue("tex", out string hmaC) && hmaC == "node_2_out",
                "inline heightmap3d preserves authored heightTex=global_o1 and binds upstream 2D output to tex=node_2_out");
        }

        private static void TestExportedParticleGraphIntake()
        {
            // Precompiled graph.json intake (the NMExportedGraph -> NMRenderer.GraphJson -> GraphLoader.FromJson path)
            // for an exported labelled particle program carrying seed 7 derived uniforms, owner-scoped textures,
            // multi-key scopedParams, and pointsRender scatter draw metadata.
            const string scope = "id_emit@render.pointsEmit";
            string exportedJson =
                "{" +
                "\"id\":\"-wbuz2i\"," +
                "\"source\":\"search synth, points, render\\nseed 7\\nnoise().pointsEmit(_id: \\\"emit\\\").life().pointsRender().write(o0)\\nrender(o0)\\n\"," +
                "\"renderSurface\":\"o0\"," +
                "\"passes\":[" +
                  "{\"id\":\"node_0_pass_0\",\"passType\":\"effect\",\"namespace\":\"synth\",\"func\":\"noise\",\"progName\":\"noise\",\"program\":\"node_0_noise__COLOR_MODE_1__LOOP_OFFSET_300__NOISE_TYPE_10\"," +
                    "\"defines\":{\"COLOR_MODE\":1,\"LOOP_OFFSET\":300,\"NOISE_TYPE\":10},\"inputs\":{},\"outputs\":{\"fragColor\":\"node_0_out\"}," +
                    "\"uniforms\":{\"seed\":8,\"scaleX\":75,\"scaleY\":75,\"octaves\":2},\"uniformSpecs\":{\"seed\":{\"type\":\"int\",\"min\":1,\"max\":100}}," +
                    "\"effectKey\":\"synth.noise\",\"nodeId\":\"node_0\",\"stepIndex\":0,\"scopedParams\":null}," +
                  "{\"id\":\"node_1_pass_0\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsEmit\",\"progName\":\"init\",\"program\":\"node_1_init\"," +
                    "\"defines\":{},\"inputs\":{\"xyzTex\":\"global_xyz_" + scope + "\",\"velTex\":\"global_vel_" + scope + "\",\"rgbaTex\":\"global_rgba_" + scope + "\",\"inputTex\":\"node_0_out\",\"diffuseTex\":\"none\"}," +
                    "\"outputs\":{\"outXYZ\":\"global_xyz_" + scope + "\",\"outVel\":\"global_vel_" + scope + "\",\"outRGBA\":\"global_rgba_" + scope + "\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"resetState\":false,\"particleDepth\":0,\"particleDepth_" + scope + "\":0,\"particleReset_" + scope + "\":false,\"stateSize_" + scope + "\":256,\"fieldActive\":0,\"diffuseActive\":0}," +
                    "\"uniformSpecs\":{\"stateSize\":{\"type\":\"int\",\"min\":0,\"max\":100}},\"drawBuffers\":3," +
                    "\"effectKey\":\"render.pointsEmit\",\"nodeId\":\"node_1\",\"stepIndex\":1," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"resetState\":\"particleReset_" + scope + "\",\"stateSize\":\"stateSize_" + scope + "\"}}," +
                  "{\"id\":\"node_1_pass_1\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsEmit\",\"progName\":\"passthrough\",\"program\":\"node_1_passthrough\"," +
                    "\"defines\":{},\"inputs\":{\"inputTex\":\"node_0_out\"},\"outputs\":{\"fragColor\":\"node_1_out\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"particleDepth\":0,\"stateSize_" + scope + "\":256},\"uniformSpecs\":{}," +
                    "\"effectKey\":\"render.pointsEmit\",\"nodeId\":\"node_1\",\"stepIndex\":1," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"resetState\":\"particleReset_" + scope + "\",\"stateSize\":\"stateSize_" + scope + "\"}}," +
                  "{\"id\":\"node_2_pass_0\",\"passType\":\"effect\",\"namespace\":\"points\",\"func\":\"life\",\"progName\":\"matrix\",\"program\":\"node_2_matrix\"," +
                    "\"defines\":{},\"inputs\":{},\"outputs\":{\"fragColor\":\"node_2_forceMatrix\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false,\"particleDepth_" + scope + "\":0,\"particleReset_" + scope + "\":false,\"stateSize_" + scope + "\":256}," +
                    "\"uniformSpecs\":{\"matrixSeed\":{\"type\":\"int\",\"min\":0,\"max\":1000}},\"effectKey\":\"points.life\",\"nodeId\":\"node_2\",\"stepIndex\":2,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_2_pass_1\",\"passType\":\"effect\",\"namespace\":\"points\",\"func\":\"life\",\"progName\":\"baseColor\",\"program\":\"node_2_baseColor\"," +
                    "\"defines\":{},\"inputs\":{\"xyzTex\":\"global_xyz_" + scope + "\",\"rgbaTex\":\"global_rgba_" + scope + "\",\"baseColorTex\":\"global_life_base_color_chain_0\",\"inputTex\":\"node_1_out\"}," +
                    "\"outputs\":{\"fragColor\":\"global_life_base_color_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"effectKey\":\"points.life\",\"nodeId\":\"node_2\",\"stepIndex\":2,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_2_pass_2\",\"passType\":\"effect\",\"namespace\":\"points\",\"func\":\"life\",\"progName\":\"agent\",\"program\":\"node_2_agent\"," +
                    "\"defines\":{},\"inputs\":{\"xyzTex\":\"global_xyz_" + scope + "\",\"velTex\":\"global_vel_" + scope + "\",\"rgbaTex\":\"global_rgba_" + scope + "\",\"dataTex\":\"global_life_data_chain_0\",\"forceMatrix\":\"node_2_forceMatrix\",\"baseColorTex\":\"global_life_base_color_chain_0\",\"diffuseTex\":\"none\"}," +
                    "\"outputs\":{\"outXYZ\":\"global_xyz_" + scope + "\",\"outVel\":\"global_vel_" + scope + "\",\"outRGBA\":\"global_rgba_" + scope + "\",\"outData\":\"global_life_data_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false,\"particleAdvanced\":0},\"uniformSpecs\":{},\"drawBuffers\":4," +
                    "\"effectKey\":\"points.life\",\"nodeId\":\"node_2\",\"stepIndex\":2,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_2_pass_3\",\"passType\":\"effect\",\"namespace\":\"points\",\"func\":\"life\",\"progName\":\"passthrough\",\"program\":\"node_2_passthrough\"," +
                    "\"defines\":{},\"inputs\":{\"inputTex\":\"node_1_out\"},\"outputs\":{\"fragColor\":\"node_2_out\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"effectKey\":\"points.life\",\"nodeId\":\"node_2\",\"stepIndex\":2,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_3_pass_0\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsRender\",\"progName\":\"trailDecay\",\"program\":\"node_3_trailDecay\"," +
                    "\"defines\":{},\"inputs\":{\"trailTex\":\"global_points_trail_chain_0\"},\"outputs\":{\"fragColor\":\"global_points_trail_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"effectKey\":\"render.pointsRender\",\"nodeId\":\"node_3\",\"stepIndex\":3,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_3_pass_1\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsRender\",\"progName\":\"copy\",\"program\":\"node_3_copy\"," +
                    "\"defines\":{},\"inputs\":{\"sourceTex\":\"global_points_trail_chain_0\"},\"outputs\":{\"fragColor\":\"global_points_trail_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"effectKey\":\"render.pointsRender\",\"nodeId\":\"node_3\",\"stepIndex\":3,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_3_pass_2\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsRender\",\"progName\":\"deposit\",\"program\":\"node_3_deposit__VIEW_MODE_0\"," +
                    "\"defines\":{\"VIEW_MODE\":0},\"inputs\":{\"xyzTex\":\"global_xyz_" + scope + "\",\"rgbaTex\":\"global_rgba_" + scope + "\"},\"outputs\":{\"fragColor\":\"global_points_trail_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"viewMode\":0,\"rotation\":[17.1887,0,0],\"translation\":[0,0,0],\"particleDepth\":0,\"particleReset\":false}," +
                    "\"uniformSpecs\":{\"viewMode\":{\"type\":\"int\",\"legacyRound\":true,\"min\":0,\"max\":2},\"rotation\":{\"type\":\"vec3\",\"min\":[0,0,0],\"max\":[360,360,360]},\"translation\":{\"type\":\"vec3\",\"min\":[-100,-100,-100],\"max\":[100,100,100]}}," +
                    "\"drawMode\":\"points\",\"count\":\"input\",\"blend\":true,\"conditions\":{\"runIf\":[{\"uniform\":\"viewMode\",\"equals\":0}]}," +
                    "\"effectKey\":\"render.pointsRender\",\"nodeId\":\"node_3\",\"stepIndex\":3,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_3_pass_3\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsRender\",\"progName\":\"deposit\",\"program\":\"node_3_deposit__VIEW_MODE_1\"," +
                    "\"defines\":{\"VIEW_MODE\":1},\"inputs\":{\"xyzTex\":\"global_xyz_" + scope + "\",\"rgbaTex\":\"global_rgba_" + scope + "\"},\"outputs\":{\"fragColor\":\"global_points_trail_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"viewMode\":0,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"drawMode\":\"points\",\"count\":\"input\",\"blend\":true,\"conditions\":{\"runIf\":[{\"uniform\":\"viewMode\",\"equals\":1}]}," +
                    "\"effectKey\":\"render.pointsRender\",\"nodeId\":\"node_3\",\"stepIndex\":3,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_3_pass_4\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsRender\",\"progName\":\"deposit\",\"program\":\"node_3_deposit__VIEW_MODE_2\"," +
                    "\"defines\":{\"VIEW_MODE\":2},\"inputs\":{\"xyzTex\":\"global_xyz_" + scope + "\",\"rgbaTex\":\"global_rgba_" + scope + "\"},\"outputs\":{\"fragColor\":\"global_points_trail_chain_0\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"viewMode\":0,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"drawMode\":\"points\",\"count\":\"input\",\"blend\":true,\"conditions\":{\"runIf\":[{\"uniform\":\"viewMode\",\"equals\":2}]}," +
                    "\"effectKey\":\"render.pointsRender\",\"nodeId\":\"node_3\",\"stepIndex\":3,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_3_pass_5\",\"passType\":\"effect\",\"namespace\":\"render\",\"func\":\"pointsRender\",\"progName\":\"composite\",\"program\":\"node_3_composite\"," +
                    "\"defines\":{},\"inputs\":{\"inputTex\":\"node_2_out\",\"trailTex\":\"global_points_trail_chain_0\"},\"outputs\":{\"fragColor\":\"node_3_out\"}," +
                    "\"uniforms\":{\"seed\":39,\"stateSize\":256,\"matrixSeed\":210,\"particleDepth\":0,\"particleReset\":false},\"uniformSpecs\":{}," +
                    "\"effectKey\":\"render.pointsRender\",\"nodeId\":\"node_3\",\"stepIndex\":3,\"inheritsStateSize\":true," +
                    "\"scopedParams\":{\"particleDepth\":\"particleDepth_" + scope + "\",\"particleReset\":\"particleReset_" + scope + "\"}}," +
                  "{\"id\":\"node_4_write_blit\",\"passType\":\"blit\",\"namespace\":null,\"func\":\"blit\",\"progName\":\"blit\",\"program\":\"blit\"," +
                    "\"defines\":{},\"inputs\":{\"src\":\"node_3_out\"},\"outputs\":{\"color\":\"global_o0\"},\"uniforms\":{},\"uniformSpecs\":{},\"effectKey\":null,\"nodeId\":null,\"scopedParams\":null}" +
                "]," +
                "\"allocations\":{\"node_0_out\":\"phys_0\",\"node_1_out\":\"phys_1\",\"node_2_forceMatrix\":\"phys_0\",\"node_2_out\":\"phys_0\",\"node_3_out\":\"phys_1\"}," +
                "\"textures\":{" +
                  "\"global_xyz_" + scope + "\":{\"width\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"height\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"format\":\"rgba32f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"global_vel_" + scope + "\":{\"width\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"height\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"format\":\"rgba32f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"global_rgba_" + scope + "\":{\"width\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"height\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"format\":\"rgba8\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"global_life_data_chain_0\":{\"width\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"height\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"node_2_forceMatrix\":{\"width\":8,\"height\":8,\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"global_life_base_color_chain_0\":{\"width\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"height\":{\"param\":\"stateSize_" + scope + "\",\"default\":256},\"format\":\"rgba8\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"global_points_trail_chain_0\":{\"width\":\"100%\",\"height\":\"100%\",\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"node_0_out\":{\"width\":\"screen\",\"height\":\"screen\",\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"node_1_out\":{\"width\":\"screen\",\"height\":\"screen\",\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"node_2_out\":{\"width\":\"screen\",\"height\":\"screen\",\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}," +
                  "\"node_3_out\":{\"width\":\"screen\",\"height\":\"screen\",\"format\":\"rgba16f\",\"usage\":[\"render\",\"sample\",\"copySrc\",\"copyDst\"]}" +
                "}," +
                "\"programs\":{\"blit\":{\"uniformLayout\":{},\"defines\":{}}}" +
                "}";

            RenderGraph loaded = GraphLoader.FromJson(exportedJson);
            RenderGraph roundTripped = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(loaded));
            foreach (var pair in new (string tag, RenderGraph g)[] { ("loaded", loaded), ("roundTripped", roundTripped) })
            {
                RenderGraph g = pair.g;
                Check(g.Source != null && g.Source.Contains("seed 7") && g.RenderSurface == "o0",
                    "exported particle intake (" + pair.tag + ") preserves seed 7 source and renderSurface o0");
                Check(g.Passes.Count == 14 && g.Textures.Count == 11 && g.Allocations.Count == 5 && g.Programs.Count == 1,
                    "exported particle intake (" + pair.tag + ") preserves 14 passes, 11 textures, 5 allocations, 1 program");

                Pass noisePass = g.Passes[0];
                Check(noisePass.EffectKey == "synth.noise" &&
                      noisePass.Uniforms.TryGetValue("seed", out UniformValue ns) && Math.Abs(ns.Number - 8.0) <= 1e-12 &&
                      noisePass.Defines.TryGetValue("NOISE_TYPE", out int nt) && nt == 10 &&
                      noisePass.Defines.TryGetValue("LOOP_OFFSET", out int lo) && lo == 300 &&
                      noisePass.Defines.TryGetValue("COLOR_MODE", out int cm) && cm == 1,
                    "exported particle intake (" + pair.tag + ") preserves noise seed=8 and compile-time defines");

                Pass emitPass = g.Passes[1];
                Check(emitPass.EffectKey == "render.pointsEmit" &&
                      emitPass.Uniforms.TryGetValue("seed", out UniformValue es) && Math.Abs(es.Number - 39.0) <= 1e-12 &&
                      emitPass.Inputs.TryGetValue("xyzTex", out string exyz) && exyz == "global_xyz_" + scope &&
                      emitPass.Inputs.TryGetValue("velTex", out string evel) && evel == "global_vel_" + scope &&
                      emitPass.Inputs.TryGetValue("rgbaTex", out string ergba) && ergba == "global_rgba_" + scope &&
                      emitPass.Outputs.TryGetValue("outXYZ", out string eoxyz) && eoxyz == "global_xyz_" + scope &&
                      emitPass.Outputs.TryGetValue("outVel", out string eovel) && eovel == "global_vel_" + scope &&
                      emitPass.Outputs.TryGetValue("outRGBA", out string eorgba) && eorgba == "global_rgba_" + scope &&
                      emitPass.ScopedParams != null &&
                      emitPass.ScopedParams.TryGetValue("stateSize", out string ess) && ess == "stateSize_" + scope &&
                      emitPass.ScopedParams.TryGetValue("particleDepth", out string epd) && epd == "particleDepth_" + scope &&
                      emitPass.ScopedParams.TryGetValue("resetState", out string ers) && ers == "particleReset_" + scope,
                    "exported particle intake (" + pair.tag + ") preserves emit seed=39, owner surfaces, and multi-key scopedParams");

                Pass lifeAgent = g.Passes[5];
                Check(lifeAgent.EffectKey == "points.life" &&
                      lifeAgent.InheritsStateSize &&
                      lifeAgent.Uniforms.TryGetValue("seed", out UniformValue ls) && Math.Abs(ls.Number - 39.0) <= 1e-12 &&
                      lifeAgent.Uniforms.TryGetValue("matrixSeed", out UniformValue lms) && Math.Abs(lms.Number - 210.0) <= 1e-12 &&
                      lifeAgent.Uniforms.TryGetValue("particleAdvanced", out UniformValue lpa) && Math.Abs(lpa.Number - 0.0) <= 1e-12 &&
                      lifeAgent.Uniforms.TryGetValue("particleReset", out UniformValue lpr) && lpr.Kind == UniformValueKind.Bool && !lpr.Bool &&
                      lifeAgent.Inputs.TryGetValue("xyzTex", out string lxyz) && lxyz == "global_xyz_" + scope &&
                      lifeAgent.Inputs.TryGetValue("velTex", out string lvel) && lvel == "global_vel_" + scope &&
                      lifeAgent.Inputs.TryGetValue("rgbaTex", out string lrgba) && lrgba == "global_rgba_" + scope &&
                      lifeAgent.Outputs.TryGetValue("outXYZ", out string loxyz) && loxyz == "global_xyz_" + scope &&
                      lifeAgent.Outputs.TryGetValue("outVel", out string lovel) && lovel == "global_vel_" + scope &&
                      lifeAgent.Outputs.TryGetValue("outRGBA", out string lorgba) && lorgba == "global_rgba_" + scope &&
                      lifeAgent.ScopedParams != null &&
                      lifeAgent.ScopedParams.TryGetValue("particleDepth", out string lpd) && lpd == "particleDepth_" + scope &&
                      lifeAgent.ScopedParams.TryGetValue("particleReset", out string lprs) && lprs == "particleReset_" + scope,
                    "exported particle intake (" + pair.tag + ") preserves life seed=39/matrixSeed=210, owner surfaces, and consumer scopedParams");

                for (int i = 0; i < 3; i++)
                {
                    Pass dep = g.Passes[9 + i];
                    Check(dep.EffectKey == "render.pointsRender" &&
                          dep.DrawMode == "points" && dep.CountMode == "input" && dep.Blend &&
                          dep.InheritsStateSize &&
                          dep.Defines.TryGetValue("VIEW_MODE", out int vm) && vm == i &&
                          dep.Conditions != null && dep.Conditions.RunIf.Count == 1 &&
                          dep.Conditions.RunIf[0].Uniform == "viewMode" &&
                          Math.Abs(dep.Conditions.RunIf[0].EqualsValue - i) <= 1e-12 &&
                          dep.Inputs.TryGetValue("xyzTex", out string dxyz) && dxyz == "global_xyz_" + scope &&
                          dep.Inputs.TryGetValue("rgbaTex", out string drgba) && drgba == "global_rgba_" + scope,
                        "exported particle intake (" + pair.tag + ") preserves pointsRender deposit[" + i + "] scatter metadata and owner surfaces");
                }

                Pass deposit0 = g.Passes[9];
                Check(deposit0.UniformSpecs.TryGetValue("viewMode", out UniformSpec vmSpec) &&
                      vmSpec.Type == "int" && vmSpec.LegacyRound && vmSpec.HasRange &&
                      Math.Abs(vmSpec.Min - 0.0) <= 1e-12 && Math.Abs(vmSpec.Max - 2.0) <= 1e-12 &&
                      vmSpec.MinArray == null && vmSpec.MaxArray == null,
                    "exported particle intake (" + pair.tag + ") preserves scalar viewMode uniformSpec");
                Check(deposit0.UniformSpecs.TryGetValue("rotation", out UniformSpec rotSpec) &&
                      rotSpec.Type == "vec3" && rotSpec.HasRange &&
                      SameDoubleArray(rotSpec.MinArray, new[] { 0.0, 0.0, 0.0 }) &&
                      SameDoubleArray(rotSpec.MaxArray, new[] { 360.0, 360.0, 360.0 }),
                    "exported particle intake (" + pair.tag + ") preserves pointsRender rotation vector uniformSpec bounds");
                Check(deposit0.UniformSpecs.TryGetValue("translation", out UniformSpec trSpec) &&
                      trSpec.Type == "vec3" && trSpec.HasRange &&
                      SameDoubleArray(trSpec.MinArray, new[] { -100.0, -100.0, -100.0 }) &&
                      SameDoubleArray(trSpec.MaxArray, new[] { 100.0, 100.0, 100.0 }),
                    "exported particle intake (" + pair.tag + ") preserves pointsRender translation vector uniformSpec bounds");

                Pass blit = g.Passes[13];
                Check(blit.PassType == PassType.Blit &&
                      blit.Inputs.TryGetValue("src", out string bsrc) && bsrc == "node_3_out" &&
                      blit.Outputs.TryGetValue("color", out string bout) && bout == "global_o0",
                    "exported particle intake (" + pair.tag + ") preserves final write blit to global_o0");

                foreach (var texEntry in new (string name, string fmt)[]
                {
                    ("global_xyz_" + scope, "rgba32f"),
                    ("global_vel_" + scope, "rgba32f"),
                    ("global_rgba_" + scope, "rgba8")
                })
                {
                    Check(g.Textures.TryGetValue(texEntry.name, out TextureSpec ts) &&
                          ts.Format == texEntry.fmt &&
                          ts.Width.Kind == DimKind.Param && ts.Width.Param == "stateSize_" + scope && ts.Width.DefaultValue == 256 &&
                          ts.Height.Kind == DimKind.Param && ts.Height.Param == "stateSize_" + scope && ts.Height.DefaultValue == 256,
                        "exported particle intake (" + pair.tag + ") preserves owner texture spec " + texEntry.name);
                }

                var preflight = GraphPreflight.Preflight(g, 4096, 0);
                Check(preflight.Clamps.Count == 0,
                    "exported particle intake (" + pair.tag + ") passes GraphPreflight with 0 clamps");

                var poolable = TexturePoolability.ComputePoolable(g);
                Check(poolable.SetEquals(new[] { "node_1_out", "node_3_out" }) &&
                      !poolable.Contains("global_xyz_" + scope) &&
                      !poolable.Contains("global_vel_" + scope) &&
                      !poolable.Contains("global_rgba_" + scope),
                    "exported particle intake (" + pair.tag + ") keeps owner particle surfaces non-poolable");
            }

            // Unlabelled control payload keeps positional node_1 particle scope distinct from id_emit@render.pointsEmit.
            string unlabelledJson = exportedJson
                .Replace("pointsEmit(_id: \\\"emit\\\")", "pointsEmit()")
                .Replace(scope, "node_1")
                .Replace("\"seed\":39", "\"seed\":93");
            RenderGraph unlabelledLoaded = GraphLoader.FromJson(unlabelledJson);
            Check(unlabelledLoaded.Textures.ContainsKey("global_xyz_node_1") &&
                  !unlabelledLoaded.Textures.ContainsKey("global_xyz_" + scope) &&
                  unlabelledLoaded.Passes[1].Uniforms.TryGetValue("seed", out UniformValue us) && Math.Abs(us.Number - 93.0) <= 1e-12 &&
                  unlabelledLoaded.Passes[5].Inputs.TryGetValue("velTex", out string uvel) && uvel == "global_vel_node_1",
                "exported unlabelled particle payload keeps positional node_1 surfaces distinct from labelled emit owner");
        }

        private static bool SameDoubleArray(double[] actual, double[] expected)
        {
            if (actual == null || expected == null || actual.Length != expected.Length) return false;
            for (int i = 0; i < actual.Length; i++)
                if (Math.Abs(actual[i] - expected[i]) > 1e-12) return false;
            return true;
        }

        private static void TestVectorUniformSpecRoundTrip()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));
            double[] rotMin = { 0.0, 0.0, 0.0 };
            double[] rotMax = { 360.0, 360.0, 360.0 };
            double[] trMin = { -100.0, -100.0, -100.0 };
            double[] trMax = { 100.0, 100.0, 100.0 };

            // Real pointsRender and pointsBillboardRender graphs must round-trip byte-identically
            // through GraphLoader.FromJson -> DslCompiler.ToNormalizedJson with rotation/translation
            // vector min/max arrays and scalar/absent uniformSpecs preserved.
            var realCases = new (string label, string effectKey, string dsl)[]
            {
                ("pointsRender", "render.pointsRender",
                    "search synth, points, render\nseed 7\nnoise().pointsEmit(_id: \"emit\").life().pointsRender().write(o0)\nrender(o0)\n"),
                ("pointsBillboardRender", "render.pointsBillboardRender",
                    "search synth, points, render\nnoise().write(o1)\nsolid().pointsEmit(_id: \"emit\", stateSize: x64, heightTex: o1).heightGrid().pointsBillboardRender().write(o0)\nrender(o0)\n"),
            };

            foreach (var c in realCases)
            {
                RenderGraph compiled = DslCompiler.Compile(c.dsl, reg);
                string liveJson = DslCompiler.ToNormalizedJson(compiled);
                RenderGraph loaded = GraphLoader.FromJson(liveJson);
                string rtJson = DslCompiler.ToNormalizedJson(loaded);
                Check(rtJson == liveJson, c.label + " round-trip through GraphLoader is byte-identical");

                var renderPasses = loaded.Passes.FindAll(p => p.EffectKey == c.effectKey);
                Check(renderPasses.Count > 0, c.label + " has render passes to inspect");
                bool allVectorSpecsMatch = true;
                foreach (Pass rp in renderPasses)
                {
                    if (!rp.UniformSpecs.TryGetValue("rotation", out UniformSpec rot) ||
                        rot.Type != "vec3" || !rot.HasRange ||
                        !SameDoubleArray(rot.MinArray, rotMin) || !SameDoubleArray(rot.MaxArray, rotMax) ||
                        !rp.UniformSpecs.TryGetValue("translation", out UniformSpec tr) ||
                        tr.Type != "vec3" || !tr.HasRange ||
                        !SameDoubleArray(tr.MinArray, trMin) || !SameDoubleArray(tr.MaxArray, trMax))
                    {
                        allVectorSpecsMatch = false;
                        break;
                    }
                }
                Check(allVectorSpecsMatch, c.label + " preserves rotation/translation MinArray and MaxArray on every pass");

                // Scalar and absent-range controls in the same loaded graph stay intact.
                Pass noisePass = loaded.Passes.Find(p => p.EffectKey == "synth.noise");
                Check(noisePass != null &&
                      noisePass.UniformSpecs.TryGetValue("seed", out UniformSpec seedSpec) &&
                      seedSpec.Type == "int" && seedSpec.HasRange &&
                      Math.Abs(seedSpec.Min - 1.0) <= 1e-12 && Math.Abs(seedSpec.Max - 100.0) <= 1e-12 &&
                      seedSpec.MinArray == null && seedSpec.MaxArray == null,
                    c.label + " preserves scalar seed uniformSpec");
                Check(noisePass != null &&
                      noisePass.UniformSpecs.TryGetValue("type", out UniformSpec typeSpec) &&
                      typeSpec.Type == "int" && !typeSpec.HasRange &&
                      typeSpec.MinArray == null && typeSpec.MaxArray == null,
                    c.label + " preserves absent-range int uniformSpec");
            }

            // Direct loader controls: scalar, absent, general vector length (vec2), and malformed array inputs.
            string controlJson =
                "{" +
                "\"renderSurface\":\"o0\"," +
                "\"passes\":[{" +
                  "\"id\":\"p0\",\"passType\":\"effect\",\"namespace\":\"synth\",\"func\":\"noise\",\"progName\":\"noise\",\"program\":\"p0\"," +
                  "\"defines\":{},\"inputs\":{},\"outputs\":{\"fragColor\":\"global_o0\"},\"uniforms\":{}," +
                  "\"uniformSpecs\":{" +
                    "\"scalarFloat\":{\"type\":\"float\",\"min\":-2.5,\"max\":7.5}," +
                    "\"absentInt\":{\"type\":\"int\"}," +
                    "\"vec2Bounds\":{\"type\":\"vec2\",\"min\":[-1,0],\"max\":[1,2]}," +
                    "\"badLen\":{\"type\":\"vec3\",\"min\":[0,0],\"max\":[1,1,1]}," +
                    "\"emptyArr\":{\"type\":\"vec3\",\"min\":[],\"max\":[]}," +
                    "\"badElem\":{\"type\":\"vec3\",\"min\":[0,\"x\",0],\"max\":[1,1,1]}," +
                    "\"mixed\":{\"type\":\"vec3\",\"min\":0,\"max\":[1,1,1]}," +
                    "\"onlyMin\":{\"type\":\"vec3\",\"min\":[0,0,0]}" +
                  "}" +
                "}]," +
                "\"allocations\":{},\"textures\":{},\"programs\":{}" +
                "}";
            RenderGraph ctrl = GraphLoader.FromJson(controlJson);
            var ctrlSpecs = ctrl.Passes[0].UniformSpecs;
            Check(ctrlSpecs["scalarFloat"].HasRange &&
                  Math.Abs(ctrlSpecs["scalarFloat"].Min - (-2.5)) <= 1e-12 &&
                  Math.Abs(ctrlSpecs["scalarFloat"].Max - 7.5) <= 1e-12 &&
                  ctrlSpecs["scalarFloat"].MinArray == null && ctrlSpecs["scalarFloat"].MaxArray == null,
                "control scalar uniformSpec preserves numeric min/max");
            Check(!ctrlSpecs["absentInt"].HasRange &&
                  Math.Abs(ctrlSpecs["absentInt"].Min - 0.0) <= 1e-12 &&
                  Math.Abs(ctrlSpecs["absentInt"].Max - 100.0) <= 1e-12 &&
                  ctrlSpecs["absentInt"].MinArray == null && ctrlSpecs["absentInt"].MaxArray == null,
                "control absent uniformSpec keeps HasRange=false and default scalar fields");
            Check(ctrlSpecs["vec2Bounds"].HasRange &&
                  SameDoubleArray(ctrlSpecs["vec2Bounds"].MinArray, new[] { -1.0, 0.0 }) &&
                  SameDoubleArray(ctrlSpecs["vec2Bounds"].MaxArray, new[] { 1.0, 2.0 }),
                "control vec2 uniformSpec preserves equal-length numeric array bounds");
            foreach (string badKey in new[] { "badLen", "emptyArr", "badElem", "mixed", "onlyMin" })
            {
                UniformSpec bad = ctrlSpecs[badKey];
                Check(!bad.HasRange && bad.MinArray == null && bad.MaxArray == null,
                    "malformed array uniformSpec " + badKey + " leaves HasRange=false and arrays null");
            }
            string ctrlRt = DslCompiler.ToNormalizedJson(ctrl);
            Check(ctrlRt.Contains("\"scalarFloat\":{\"type\":\"float\",\"min\":-2.5,\"max\":7.5}") &&
                  ctrlRt.Contains("\"absentInt\":{\"type\":\"int\"}") &&
                  ctrlRt.Contains("\"vec2Bounds\":{\"type\":\"vec2\",\"min\":[-1,0],\"max\":[1,2]}") &&
                  ctrlRt.Contains("\"badLen\":{\"type\":\"vec3\"}") &&
                  ctrlRt.Contains("\"emptyArr\":{\"type\":\"vec3\"}") &&
                  ctrlRt.Contains("\"badElem\":{\"type\":\"vec3\"}") &&
                  ctrlRt.Contains("\"mixed\":{\"type\":\"vec3\"}") &&
                  ctrlRt.Contains("\"onlyMin\":{\"type\":\"vec3\"}"),
                "control uniformSpecs serialize cleanly without throwing on malformed array ranges");

            // Existing error behavior on invalid uniformSpec field types remains unchanged.
            bool threwOnBadType = false;
            try
            {
                GraphLoader.FromJson(
                    "{\"renderSurface\":\"o0\",\"passes\":[{\"id\":\"p0\",\"passType\":\"effect\"," +
                    "\"defines\":{},\"inputs\":{},\"outputs\":{},\"uniforms\":{}," +
                    "\"uniformSpecs\":{\"bad\":{\"type\":123}}}]," +
                    "\"allocations\":{},\"textures\":{},\"programs\":{}}");
            }
            catch (InvalidOperationException)
            {
                threwOnBadType = true;
            }
            Check(threwOnBadType, "invalid uniformSpec type still throws InvalidOperationException");
        }

        private static void TestExportedProgramCameraIntake()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            // 1. Explicit literal camera(...) on a 2.x particle program: every view/projection
            //    field (pos, target, up, fov, height, near, far) survives GraphLoader.FromJson,
            //    GraphPreflight, and byte-identical re-serialization.
            string literalDsl =
                "search synth, points, render\n" +
                "camera(pos: [1.5, 2.5, 6], target: [-0.5, 0.25, 0], up: [0, 0, 1], fov: 35, height: 4.5, near: 0.25, far: 250)\n" +
                "noise().pointsEmit().life().pointsRender().write(o0)\n" +
                "render(o0)\n";
            string literalJson = DslCompiler.ToNormalizedJson(DslCompiler.Compile(literalDsl, reg));
            const string expectedLiteralCameraJson =
                "\"camera\":{\"source\":\"statement\",\"fields\":{\"pos\":[1.5,2.5,6],\"target\":[-0.5,0.25,0],\"up\":[0,0,1],\"fov\":35,\"height\":4.5,\"near\":0.25,\"far\":250},\"bound\":[]}";
            Check(literalJson.Contains(expectedLiteralCameraJson),
                "exported literal camera payload carries exact source, view/projection fields, and empty bound list");

            RenderGraph litLoaded = GraphLoader.FromJson(literalJson);
            RenderGraph litRoundTripped = GraphLoader.FromJson(DslCompiler.ToNormalizedJson(litLoaded));
            foreach (var pair in new (string tag, RenderGraph g)[] { ("loaded", litLoaded), ("roundTripped", litRoundTripped) })
            {
                ProgramCameraSpec cam = pair.g.Camera;
                Check(cam != null &&
                      SameDoubleArray(cam.Pos, new[] { 1.5, 2.5, 6.0 }) &&
                      SameDoubleArray(cam.Target, new[] { -0.5, 0.25, 0.0 }) &&
                      SameDoubleArray(cam.Up, new[] { 0.0, 0.0, 1.0 }) &&
                      Math.Abs(cam.Fov - 35.0) <= 1e-12 &&
                      Math.Abs(cam.Height - 4.5) <= 1e-12 &&
                      Math.Abs(cam.Near - 0.25) <= 1e-12 &&
                      Math.Abs(cam.Far - 250.0) <= 1e-12 &&
                      cam.Bound.Count == 0,
                    "exported literal camera (" + pair.tag + ") preserves all 7 view/projection fields");
                Check(GraphPreflight.Preflight(pair.g, 4096, 0).Clamps.Count == 0,
                    "exported literal camera (" + pair.tag + ") passes GraphPreflight with 0 clamps");
            }
            Check(DslCompiler.ToNormalizedJson(litLoaded) == literalJson,
                "exported literal camera graph round-trips byte-identically through GraphLoader");

            // 2. Explicit bound camera(...) on a seeded labelled 2.x particle program: mixed
            //    osc() + literal pos components and remaining view/projection fields survive
            //    intake and evaluate identically to live compilation.
            string boundDsl =
                "search synth, points, render\n" +
                "seed 7\n" +
                "camera(pos: [osc(sine, 0.2, 0.8), 2, 6], target: [-0.5, 0.25, 0], up: [0, 1, 0], fov: 35, height: 4.5, near: 0.25, far: 250)\n" +
                "noise().pointsEmit(_id: \"emit\").life().pointsRender().write(o0)\n" +
                "render(o0)\n";
            RenderGraph boundLive = DslCompiler.Compile(boundDsl, reg);
            string boundJson = DslCompiler.ToNormalizedJson(boundLive);
            const string expectedBoundCameraJson =
                "\"camera\":{\"source\":\"statement\",\"fields\":{\"pos\":[{\"type\":\"Oscillator\",\"oscType\":0,\"min\":0.2,\"max\":0.8,\"speed\":1,\"offset\":0,\"seed\":1},2,6],\"target\":[-0.5,0.25,0],\"up\":[0,1,0],\"fov\":35,\"height\":4.5,\"near\":0.25,\"far\":250},\"bound\":[\"pos\"]}";
            Check(boundJson.Contains(expectedBoundCameraJson),
                "exported bound camera payload carries oscillator descriptor, view/projection fields, and bound=[\"pos\"]");

            RenderGraph boundLoaded = GraphLoader.FromJson(boundJson);
            ProgramCameraSpec bcam = boundLoaded.Camera;
            Check(bcam != null &&
                  Math.Abs(bcam.Pos[1] - 2.0) <= 1e-12 && Math.Abs(bcam.Pos[2] - 6.0) <= 1e-12 &&
                  SameDoubleArray(bcam.Target, new[] { -0.5, 0.25, 0.0 }) &&
                  SameDoubleArray(bcam.Up, new[] { 0.0, 1.0, 0.0 }) &&
                  Math.Abs(bcam.Fov - 35.0) <= 1e-12 &&
                  Math.Abs(bcam.Height - 4.5) <= 1e-12 &&
                  Math.Abs(bcam.Near - 0.25) <= 1e-12 &&
                  Math.Abs(bcam.Far - 250.0) <= 1e-12 &&
                  bcam.Bound.Count == 1 && bcam.Bindings.TryGetValue("pos", out JsonValue[] posBindings) &&
                  posBindings != null && posBindings.Length == 3 &&
                  posBindings[0] != null && posBindings[0].Get("type").AsString == "Oscillator" &&
                  Math.Abs(posBindings[0].Get("min").AsNumber - 0.2) <= 1e-12 &&
                  Math.Abs(posBindings[0].Get("max").AsNumber - 0.8) <= 1e-12 &&
                  posBindings[1] == null && posBindings[2] == null,
                "exported bound camera preserves oscillator binding and literal view/projection fields");
            var camPosRange = new UniformSpec { Min = -100, Max = 100 };
            double loadedPosX0 = Automation.Evaluate(bcam.Bindings["pos"][0], 0.0, camPosRange);
            double livePosX0 = Automation.Evaluate(boundLive.Camera.Bindings["pos"][0], 0.0, camPosRange);
            double loadedPosXHalf = Automation.Evaluate(bcam.Bindings["pos"][0], 0.5, camPosRange);
            double livePosXHalf = Automation.Evaluate(boundLive.Camera.Bindings["pos"][0], 0.5, camPosRange);
            CheckApprox(loadedPosX0, livePosX0, 1e-12,
                "exported bound camera oscillator at t=0 evaluates identically to live compiler");
            CheckApprox(loadedPosXHalf, livePosXHalf, 1e-12,
                "exported bound camera oscillator at t=0.5 evaluates identically to live compiler");
            Check(Math.Abs(loadedPosXHalf - loadedPosX0) > 1.0,
                "exported bound camera oscillator animates eye X across frames");
            Check(DslCompiler.ToNormalizedJson(boundLoaded) == boundJson,
                "exported bound camera graph round-trips byte-identically through GraphLoader");

            // 3. Partial camera.fields object overrides declared view/projection fields while
            //    retaining ProgramCameraSpec defaults for omitted fields.
            string partialCameraJson =
                "{\"id\":\"cam-partial\",\"renderSurface\":\"o0\",\"passes\":[],\"allocations\":{},\"textures\":{},\"programs\":{}," +
                "\"camera\":{\"source\":\"statement\",\"fields\":{\"pos\":[2,3,7],\"fov\":30},\"bound\":[]}}";
            RenderGraph partialLoaded = GraphLoader.FromJson(partialCameraJson);
            Check(partialLoaded.Camera != null &&
                  SameDoubleArray(partialLoaded.Camera.Pos, new[] { 2.0, 3.0, 7.0 }) &&
                  SameDoubleArray(partialLoaded.Camera.Target, new[] { 0.0, 0.0, 0.0 }) &&
                  SameDoubleArray(partialLoaded.Camera.Up, new[] { 0.0, 1.0, 0.0 }) &&
                  Math.Abs(partialLoaded.Camera.Fov - 30.0) <= 1e-12 &&
                  Math.Abs(partialLoaded.Camera.Height - 2.0) <= 1e-12 &&
                  Math.Abs(partialLoaded.Camera.Near - 0.1) <= 1e-12 &&
                  Math.Abs(partialLoaded.Camera.Far - 1000.0) <= 1e-12 &&
                  partialLoaded.Camera.Bound.Count == 0,
                "partial camera.fields overrides declared pos/fov and retains default view/projection fallbacks");

            // 4. Missing camera (as emitted when source === "default") and explicit camera: null
            //    both decode to RenderGraph.Camera == null, retaining UniformBinder.DefaultCamera
            //    (new ProgramCameraSpec()) fallback values.
            string absentDsl =
                "search synth, points, render\n" +
                "noise().pointsEmit().life().pointsRender().write(o0)\n" +
                "render(o0)\n";
            string absentJson = DslCompiler.ToNormalizedJson(DslCompiler.Compile(absentDsl, reg));
            Check(!absentJson.Contains("\"camera\":"),
                "missing camera program omits camera key from normalized JSON");
            RenderGraph absentLoaded = GraphLoader.FromJson(absentJson);
            Check(absentLoaded.Camera == null && DslCompiler.ToNormalizedJson(absentLoaded) == absentJson,
                "missing camera payload decodes to Camera == null and round-trips without camera");

            string nullCameraJson =
                "{\"id\":\"cam-null\",\"renderSurface\":\"o0\",\"passes\":[],\"allocations\":{},\"textures\":{},\"programs\":{},\"camera\":null}";
            RenderGraph nullCamLoaded = GraphLoader.FromJson(nullCameraJson);
            Check(nullCamLoaded.Camera == null && !DslCompiler.ToNormalizedJson(nullCamLoaded).Contains("\"camera\":"),
                "explicit camera: null decodes to Camera == null and re-serializes without camera");

            var defaultFallback = new ProgramCameraSpec();
            Check(SameDoubleArray(defaultFallback.Pos, new[] { 0.0, 0.0, 5.0 }) &&
                  SameDoubleArray(defaultFallback.Target, new[] { 0.0, 0.0, 0.0 }) &&
                  SameDoubleArray(defaultFallback.Up, new[] { 0.0, 1.0, 0.0 }) &&
                  Math.Abs(defaultFallback.Fov - 60.0) <= 1e-12 &&
                  Math.Abs(defaultFallback.Height - 2.0) <= 1e-12 &&
                  Math.Abs(defaultFallback.Near - 0.1) <= 1e-12 &&
                  Math.Abs(defaultFallback.Far - 1000.0) <= 1e-12 &&
                  defaultFallback.Bound.Count == 0,
                "ProgramCameraSpec default fallback retains expected view/projection defaults");
        }

        private static void TestColorVectorCoercion()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            void AssertUniformVector(string label, string src, string effectKey, string uniformName,
                double[] expected, int expectedS002, string expectedDiagSubstr = null)
            {
                var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                int s002 = 0;
                bool matchedSubstr = expectedDiagSubstr == null;
                foreach (var diag in val.Diagnostics)
                {
                    if (diag.Code == "S002") s002++;
                    if (expectedDiagSubstr != null && diag.Message != null && diag.Message.Contains(expectedDiagSubstr))
                        matchedSubstr = true;
                }
                Check(s002 == expectedS002 && val.Diagnostics.Count == expectedS002,
                    label + ": expected " + expectedS002 + " S002 diagnostic(s) (got s002=" + s002 + ", total=" + val.Diagnostics.Count + ")");
                Check(matchedSubstr, label + ": expected diagnostic substring '" + expectedDiagSubstr + "'");

                RenderGraph graph = DslCompiler.Compile(src, reg);
                Pass pass = graph.Passes.Find(p => p.EffectKey == effectKey);
                UniformValue uv = null;
                bool matches = pass != null && pass.Uniforms.TryGetValue(uniformName, out uv) &&
                    uv.Kind == UniformValueKind.NumberArray && uv.NumberArray != null &&
                    uv.NumberArray.Count == expected.Length;
                if (matches)
                {
                    for (int k = 0; k < expected.Length; k++)
                        if (Math.Abs(uv.NumberArray[k] - expected[k]) > 1e-12) { matches = false; break; }
                }
                Check(matches,
                    label + ": " + effectKey + "." + uniformName + " matches [" + string.Join(", ", expected) + "]");
            }

            // 1. Named, positional, and let-bound vec3/vec4 color arguments on synth.solid
            //    resolve to the authored color instead of falling back to default grey [0.5, 0.5, 0.5].
            AssertUniformVector("solid default grey control",
                "search synth, render\nsolid().write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 0);
            AssertUniformVector("solid named vec3 red",
                "search synth, render\nsolid(color: vec3(1, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0 }, 0);
            AssertUniformVector("solid positional vec3 red",
                "search synth, render\nsolid(vec3(1, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0 }, 0);
            AssertUniformVector("solid named vec4 red+alpha",
                "search synth, render\nsolid(color: vec4(1, 0, 0, 0.5)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0, 0.5 }, 0);
            AssertUniformVector("solid positional vec4 red+alpha",
                "search synth, render\nsolid(vec4(1, 0, 0, 0.5)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0, 0.5 }, 0);
            AssertUniformVector("solid let-bound named vec3 red",
                "search synth, render\nlet c = vec3(1, 0, 0)\nsolid(color: c).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0 }, 0);
            AssertUniformVector("solid let-bound positional vec3 red",
                "search synth, render\nlet c = vec3(1, 0, 0)\nsolid(c).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0 }, 0);
            AssertUniformVector("solid let-bound named vec4 red+alpha",
                "search synth, render\nlet c = vec4(1, 0, 0, 0.5)\nsolid(color: c).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0, 0.5 }, 0);
            AssertUniformVector("solid let-bound component inside vec3",
                "search synth, render\nlet r = 1\nsolid(color: vec3(r, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0 }, 0);
            AssertUniformVector("solid signed/unclamped vec3 components",
                "search synth, render\nsolid(color: vec3(-0.25, 0.5, 1.5)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { -0.25, 0.5, 1.5 }, 0);
            AssertUniformVector("solid hex color remains 4-component",
                "search synth, render\nsolid(color: #ff0000).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0, 1.0 }, 0);

            // 2. Color global with 4-component default (vec4 rewritten to color by EffectRegistry)
            //    preserves both vec4 and vec3 supplied components.
            AssertUniformVector("remap zone0_bounds vec4",
                "search synth, render\nremap(zone0_bounds: vec4(0.1, 0.2, 0.8, 0.9)).write(o0)\nrender(o0)\n",
                "synth.remap", "zone0_bounds", new[] { 0.1, 0.2, 0.8, 0.9 }, 0);
            AssertUniformVector("remap zone0_bounds vec3",
                "search synth, render\nremap(zone0_bounds: vec3(0.1, 0.2, 0.8)).write(o0)\nrender(o0)\n",
                "synth.remap", "zone0_bounds", new[] { 0.1, 0.2, 0.8 }, 0);

            // 3. Bad arity, wrong constructor, kwargs, non-finite elements, and non-number elements
            //    keep the official S002 diagnostic and fallback behavior.
            AssertUniformVector("solid bad constructor vec2 falls back to default",
                "search synth, render\nsolid(color: vec2(1, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1);
            AssertUniformVector("solid bad arity vec3(2) falls back to default",
                "search synth, render\nsolid(color: vec3(1, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1);
            AssertUniformVector("solid bad arity vec3(4) falls back to default",
                "search synth, render\nsolid(color: vec3(1, 0, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1);
            AssertUniformVector("solid bad arity vec4(3) falls back to default",
                "search synth, render\nsolid(color: vec4(1, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1);
            AssertUniformVector("solid vec3 kwargs-only falls back to default",
                "search synth, render\nsolid(color: vec3(x: 1, y: 0, z: 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1);
            AssertUniformVector("solid vec4 kwargs-only falls back to default",
                "search synth, render\nsolid(color: vec4(x: 1, y: 0, z: 0, w: 1)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1);
            AssertUniformVector("solid vec3 +Infinity falls back to default",
                "search synth, render\nsolid(color: vec3(1 / 0, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1, "requires a finite number");
            AssertUniformVector("solid vec3 NaN falls back to default",
                "search synth, render\nsolid(color: vec3(0 / 0, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1, "requires a finite number");
            AssertUniformVector("solid vec4 -Infinity falls back to default",
                "search synth, render\nsolid(color: vec4(1, -1 / 0, 0, 1)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1, "requires a finite number");
            AssertUniformVector("solid let-bound Infinity falls back to default",
                "search synth, render\nlet inf = 1 / 0\nsolid(color: vec3(inf, 0, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 0.5, 0.5, 0.5 }, 1, "requires a finite number");
            AssertUniformVector("solid vec3 non-number component replaces element with 0",
                "search synth, render\nsolid(color: vec3(1, true, 0)).write(o0)\nrender(o0)\n",
                "synth.solid", "color", new[] { 1.0, 0.0, 0.0 }, 1);
        }

        private static void TestVec2AndVec3InvalidArgumentDefaults()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            void AssertVecCase(string label, string src, string effectKey, string uniformName,
                double[] expected, string expectedCode, int expectedCount, string expectedSubstr = null)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    int matchedCode = 0;
                    bool matchedSubstr = expectedSubstr == null;
                    foreach (var d in val.Diagnostics)
                    {
                        if (expectedCode != null && d.Code == expectedCode) matchedCode++;
                        if (expectedSubstr != null && d.Message != null && d.Message.Contains(expectedSubstr))
                            matchedSubstr = true;
                    }
                    Check(matchedCode == expectedCount && val.Diagnostics.Count == expectedCount,
                        label + ": expected " + expectedCount + " " + (expectedCode ?? "none") +
                        " diagnostic(s) (got matched=" + matchedCode + ", total=" + val.Diagnostics.Count + ")");
                    Check(matchedSubstr, label + ": expected diagnostic substring '" + expectedSubstr + "'");

                    // Error-severity diagnostics (S001, S003) block DslCompiler.Compile; inspect validated plan args instead.
                    if (expectedCode == "S001" || expectedCode == "S003")
                    {
                        Step step = null;
                        foreach (var s in val.Plans[0].Chain)
                            if (s.Op == effectKey) { step = s; break; }
                        ArgValue av = step?.Args.Get(uniformName);
                        bool argOk = av != null && av.Kind == ArgKind.NumberArray && av.NumberArray != null &&
                            av.NumberArray.Count == expected.Length;
                        for (int k = 0; argOk && k < expected.Length; k++)
                            if (Math.Abs(av.NumberArray[k] - expected[k]) > 1e-12) argOk = false;
                        Check(argOk, label + ": validated arg " + effectKey + "." + uniformName + " defaults to [" + string.Join(", ", expected) + "]");
                        return;
                    }

                    RenderGraph graph = DslCompiler.Compile(src, reg);
                    Pass pass = graph.Passes.Find(p => p.EffectKey == effectKey);
                    UniformValue uv = null;
                    bool ok = pass != null && pass.Uniforms.TryGetValue(uniformName, out uv) &&
                        uv.Kind == UniformValueKind.NumberArray && uv.NumberArray != null &&
                        uv.NumberArray.Count == expected.Length;
                    for (int k = 0; ok && k < expected.Length; k++)
                        if (Math.Abs(uv.NumberArray[k] - expected[k]) > 1e-12) ok = false;
                    Check(ok, label + ": " + effectKey + "." + uniformName + " matches [" + string.Join(", ", expected) + "]");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            // 1. vec2 parameter rejects scalars, booleans, colors, state identifiers, kwargs, strings, undefined vars, and non-finite components.
            AssertVecCase("media imageSize scalar number defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: 0.5).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1);
            AssertVecCase("media imageSize boolean defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: true).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1);
            AssertVecCase("media imageSize color defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: #ff0000).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1);
            AssertVecCase("media imageSize state ident defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: time).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1);
            AssertVecCase("media imageSize mixed-kw vec2 defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: vec2(512, 256, x: 1)).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1);
            AssertVecCase("media imageSize +Infinity defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: vec2(1 / 0, 256)).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1, "requires a finite number");
            AssertVecCase("media imageSize NaN defaults to [1024, 1024]",
                "search synth, render\nseed 7\nmedia(imageSize: vec2(512, 0 / 0)).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S002", 1, "requires a finite number");
            AssertVecCase("media imageSize string emits S001 and defaults",
                "search synth, render\nseed 7\nmedia(imageSize: \"1024\").write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S001", 1, "vec2 parameter 'imageSize'");
            AssertVecCase("media imageSize undefined ident emits S003 and defaults",
                "search synth, render\nseed 7\nmedia(imageSize: missingVar).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 1024.0, 1024.0 }, "S003", 1);
            AssertVecCase("media imageSize valid vec2 control",
                "search synth, render\nseed 7\nmedia(imageSize: vec2(512, 256)).write(o0)\nrender(o0)\n",
                "synth.media", "imageSize", new[] { 512.0, 256.0 }, null, 0);

            // 2. vec3 parameters refuse infinite and NaN components with S002 and fall back to default.
            AssertVecCase("celShading lightDirection +Infinity defaults to [0.5, 0.5, 1]",
                "search synth, filter, render\nseed 7\nnoise().celShading(lightDirection: vec3(1 / 0, 0, 0)).write(o0)\nrender(o0)\n",
                "filter.celShading", "lightDirection", new[] { 0.5, 0.5, 1.0 }, "S002", 1, "requires a finite number");
            AssertVecCase("celShading lightDirection -Infinity defaults to [0.5, 0.5, 1]",
                "search synth, filter, render\nseed 7\nnoise().celShading(lightDirection: vec3(-1 / 0, 0, 0)).write(o0)\nrender(o0)\n",
                "filter.celShading", "lightDirection", new[] { 0.5, 0.5, 1.0 }, "S002", 1, "requires a finite number");
            AssertVecCase("celShading lightDirection NaN defaults to [0.5, 0.5, 1]",
                "search synth, filter, render\nseed 7\nnoise().celShading(lightDirection: vec3(0, 0 / 0, 0)).write(o0)\nrender(o0)\n",
                "filter.celShading", "lightDirection", new[] { 0.5, 0.5, 1.0 }, "S002", 1, "requires a finite number");
            AssertVecCase("celShading lightDirection valid vec3 control",
                "search synth, filter, render\nseed 7\nnoise().celShading(lightDirection: vec3(0.2, 0.4, 0.8)).write(o0)\nrender(o0)\n",
                "filter.celShading", "lightDirection", new[] { 0.2, 0.4, 0.8 }, null, 0);
            AssertVecCase("grade shadowTint +Infinity defaults to [0.5, 0.5, 0.5]",
                "search synth, filter, render\nseed 7\nnoise().grade(shadowTint: vec3(1 / 0, 0, 0)).write(o0)\nrender(o0)\n",
                "filter.grade", "shadowTint", new[] { 0.5, 0.5, 0.5 }, "S002", 1, "requires a finite number");
            AssertVecCase("grade shadowTint NaN defaults to [0.5, 0.5, 0.5]",
                "search synth, filter, render\nseed 7\nnoise().grade(shadowTint: vec3(0, 0 / 0, 0)).write(o0)\nrender(o0)\n",
                "filter.grade", "shadowTint", new[] { 0.5, 0.5, 0.5 }, "S002", 1, "requires a finite number");
            AssertVecCase("grade shadowTint let-bound Infinity defaults to [0.5, 0.5, 0.5]",
                "search synth, filter, render\nseed 7\nlet inf = 1 / 0\nnoise().grade(shadowTint: vec3(inf, 0, 0)).write(o0)\nrender(o0)\n",
                "filter.grade", "shadowTint", new[] { 0.5, 0.5, 0.5 }, "S002", 1, "requires a finite number");
            AssertVecCase("grade shadowTint valid vec3 control",
                "search synth, filter, render\nseed 7\nnoise().grade(shadowTint: vec3(0.1, 0.2, 0.3)).write(o0)\nrender(o0)\n",
                "filter.grade", "shadowTint", new[] { 0.1, 0.2, 0.3 }, null, 0);
        }

        private static void TestStringChoiceArguments()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            void AssertValidTextChoice(string label, string src, string paramName, string expectedValue)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    Check(val.Diagnostics.Count == 0,
                        label + ": expected 0 diagnostics (got " + val.Diagnostics.Count +
                        (val.Diagnostics.Count > 0 ? ": " + val.Diagnostics[0].Code + " " + val.Diagnostics[0].Message : "") + ")");
                    RenderGraph graph = DslCompiler.Compile(src, reg);
                    Pass pass = graph.Passes.Find(p => p.EffectKey == "filter.text");
                    UniformValue uv = null;
                    bool ok = pass != null && pass.Uniforms.TryGetValue(paramName, out uv) &&
                        uv.Kind == UniformValueKind.String && uv.String == expectedValue;
                    Check(ok, label + ": filter.text." + paramName + " == '" + expectedValue + "' (got " +
                        (uv != null ? uv.Kind + ":" + uv.String : "missing") + ")");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            void AssertInvalidTextChoice(string label, string src, string paramName, string expectedDefault,
                string expectedSubstr)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    bool hasS001 = val.Diagnostics.Count == 1 && val.Diagnostics[0].Code == "S001";
                    Check(hasS001, label + ": expected 1 S001 diagnostic (got count=" + val.Diagnostics.Count +
                        (val.Diagnostics.Count > 0 ? ", code=" + val.Diagnostics[0].Code : "") + ")");
                    bool hasSubstr = val.Diagnostics.Count > 0 && val.Diagnostics[0].Message != null &&
                        val.Diagnostics[0].Message.Contains(expectedSubstr);
                    Check(hasSubstr, label + ": expected diagnostic containing '" + expectedSubstr + "' (got '" +
                        (val.Diagnostics.Count > 0 ? val.Diagnostics[0].Message : "") + "')");

                    Step step = null;
                    foreach (var s in val.Plans[0].Chain)
                        if (s.Op == "filter.text") { step = s; break; }
                    ArgValue av = step?.Args.Get(paramName);
                    Check(av != null && av.Kind == ArgKind.String && av.String == expectedDefault,
                        label + ": validated arg filter.text." + paramName + " defaults to '" + expectedDefault + "'");

                    bool threw = false;
                    try { DslCompiler.Compile(src, reg); }
                    catch (CompileException cex)
                    {
                        threw = cex.Diagnostics != null && cex.Diagnostics.Count == 1 && cex.Diagnostics[0].Code == "S001";
                    }
                    Check(threw, label + ": DslCompiler.Compile refuses S001");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            // Unquoted font and justify choices.
            var validFontChoices = new (string choice, string expected)[]
            {
                ("nunito", "Nunito"),
                ("sansSerif", "sans-serif"),
                ("serif", "serif"),
                ("monospace", "monospace"),
                ("cursive", "cursive"),
                ("fantasy", "fantasy"),
            };
            foreach (var c in validFontChoices)
            {
                AssertValidTextChoice("text font bare " + c.choice,
                    "search synth, filter\nsolid().text(font: " + c.choice + ").write(o0)\nrender(o0)\n",
                    "font", c.expected);
            }

            var validJustifyChoices = new (string choice, string expected)[]
            {
                ("left", "left"),
                ("center", "center"),
                ("right", "right"),
            };
            foreach (var c in validJustifyChoices)
            {
                AssertValidTextChoice("text justify bare " + c.choice,
                    "search synth, filter\nsolid().text(justify: " + c.choice + ").write(o0)\nrender(o0)\n",
                    "justify", c.expected);
            }

            // Qualified member paths for string choices.
            AssertValidTextChoice("text font member filter.text.font.nunito",
                "search synth, filter\nsolid().text(font: filter.text.font.nunito).write(o0)\nrender(o0)\n",
                "font", "Nunito");
            AssertValidTextChoice("text font member filter.text.font.sansSerif",
                "search synth, filter\nsolid().text(font: filter.text.font.sansSerif).write(o0)\nrender(o0)\n",
                "font", "sans-serif");
            AssertValidTextChoice("text justify member filter.text.justify.right",
                "search synth, filter\nsolid().text(justify: filter.text.justify.right).write(o0)\nrender(o0)\n",
                "justify", "right");

            // Quoted strings, positional args, let bindings, and choice precedence over let.
            AssertValidTextChoice("text font quoted serif",
                "search synth, filter\nsolid().text(font: \"serif\").write(o0)\nrender(o0)\n",
                "font", "serif");
            AssertValidTextChoice("text justify quoted left",
                "search synth, filter\nsolid().text(justify: \"left\").write(o0)\nrender(o0)\n",
                "justify", "left");
            AssertValidTextChoice("text positional bare font sansSerif",
                "search synth, filter\nsolid().text(\"hi\", sansSerif).write(o0)\nrender(o0)\n",
                "font", "sans-serif");
            AssertValidTextChoice("text font let-bound quoted string",
                "search synth, filter\nlet f = \"monospace\"\nsolid().text(font: f).write(o0)\nrender(o0)\n",
                "font", "monospace");
            AssertValidTextChoice("text font own choice wins over same-named let",
                "search synth, filter\nlet serif = \"monospace\"\nsolid().text(font: serif).write(o0)\nrender(o0)\n",
                "font", "serif");

            // Invalid choice names, wrong member paths, state idents, non-choice string params, and numeric literals.
            AssertInvalidTextChoice("text font invalid nope",
                "search synth, filter\nsolid().text(font: nope).write(o0)\nrender(o0)\n",
                "font", "Nunito", "Unknown value 'nope' for 'font'. Valid values: nunito, sansSerif, serif, monospace, cursive, fantasy");
            AssertInvalidTextChoice("text justify invalid nope",
                "search synth, filter\nsolid().text(justify: nope).write(o0)\nrender(o0)\n",
                "justify", "center", "Unknown value 'nope' for 'justify'. Valid values: left, center, right");
            AssertInvalidTextChoice("text font invalid member filter.text.font.nope",
                "search synth, filter\nsolid().text(font: filter.text.font.nope).write(o0)\nrender(o0)\n",
                "font", "Nunito", "Unknown value 'filter.text.font.nope' for 'font'. Valid values: nunito, sansSerif, serif, monospace, cursive, fantasy");
            AssertInvalidTextChoice("text font wrong-param member filter.text.justify.left",
                "search synth, filter\nsolid().text(font: filter.text.justify.left).write(o0)\nrender(o0)\n",
                "font", "Nunito", "Unknown value 'filter.text.justify.left' for 'font'. Valid values: nunito, sansSerif, serif, monospace, cursive, fantasy");
            AssertInvalidTextChoice("text font short member font.nunito",
                "search synth, filter\nsolid().text(font: font.nunito).write(o0)\nrender(o0)\n",
                "font", "Nunito", "Unknown value 'font.nunito' for 'font'. Valid values: nunito, sansSerif, serif, monospace, cursive, fantasy");
            AssertInvalidTextChoice("text font state ident time",
                "search synth, filter\nsolid().text(font: time).write(o0)\nrender(o0)\n",
                "font", "Nunito", "Unknown value 'time' for 'font'. Valid values: nunito, sansSerif, serif, monospace, cursive, fantasy");
            AssertInvalidTextChoice("text non-choice string param refuses ident",
                "search synth, filter\nsolid().text(text: nunito).write(o0)\nrender(o0)\n",
                "text", "Hello World", "String parameter 'text' requires a quoted string literal, got Ident");
            AssertInvalidTextChoice("text font refuses numeric literal",
                "search synth, filter\nsolid().text(font: 42).write(o0)\nrender(o0)\n",
                "font", "Nunito", "String parameter 'font' requires a quoted string literal, got Number");

            // Numeric choices remain intact alongside string choices.
            OpSpec scrollOp = reg.GetOp("filter.scroll");
            ParamDef wrapDef = scrollOp?.Args.Find(a => a.Name == "wrap");
            Check(wrapDef != null && wrapDef.Choices != null && wrapDef.Choices.Count == 3 &&
                wrapDef.Choices["mirror"] == 0 && wrapDef.Choices["repeat"] == 1 && wrapDef.Choices["clamp"] == 2,
                "filter.scroll wrap numeric choices preserved");
            RenderGraph scrollGraph = DslCompiler.Compile(
                "search synth, filter\nsolid().scroll(wrap: repeat).write(o0)\nrender(o0)\n", reg);
            Pass scrollPass = scrollGraph.Passes.Find(p => p.EffectKey == "filter.scroll");
            Check(scrollPass != null && scrollPass.Uniforms.TryGetValue("wrap", out UniformValue wrapUv) &&
                wrapUv.Kind == UniformValueKind.Number && wrapUv.Number == 1.0,
                "filter.scroll(wrap: repeat) compiles to numeric 1");
        }

        private static void TestLetAndChoiceCollision()
        {
            EffectRegistry reg = EffectRegistry.LoadFromDirectory(Path.Combine(
                Directory.GetCurrentDirectory(), "unity", "com.noisemaker.hlsl", "Effects"));

            void AssertNumericUniform(string label, string src, string effectKey, string uniformName, double expected)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    Check(val.Diagnostics.Count == 0,
                        label + ": expected 0 diagnostics (got " + val.Diagnostics.Count +
                        (val.Diagnostics.Count > 0 ? ": " + val.Diagnostics[0].Code + " " + val.Diagnostics[0].Message : "") + ")");
                    RenderGraph graph = DslCompiler.Compile(src, reg);
                    Pass pass = graph.Passes.Find(p => p.EffectKey == effectKey);
                    UniformValue uv = null;
                    bool ok = pass != null && pass.Uniforms.TryGetValue(uniformName, out uv) &&
                        uv.Kind == UniformValueKind.Number && Math.Abs(uv.Number - expected) <= 1e-12;
                    Check(ok, label + ": " + effectKey + "." + uniformName + " == " + expected +
                        " (got " + (uv != null ? uv.Kind + ":" + uv.Number : "missing") + ")");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            void AssertStringUniform(string label, string src, string effectKey, string uniformName, string expected)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    Check(val.Diagnostics.Count == 0,
                        label + ": expected 0 diagnostics (got " + val.Diagnostics.Count +
                        (val.Diagnostics.Count > 0 ? ": " + val.Diagnostics[0].Code + " " + val.Diagnostics[0].Message : "") + ")");
                    RenderGraph graph = DslCompiler.Compile(src, reg);
                    Pass pass = graph.Passes.Find(p => p.EffectKey == effectKey);
                    UniformValue uv = null;
                    bool ok = pass != null && pass.Uniforms.TryGetValue(uniformName, out uv) &&
                        uv.Kind == UniformValueKind.String && uv.String == expected;
                    Check(ok, label + ": " + effectKey + "." + uniformName + " == '" + expected +
                        "' (got " + (uv != null ? uv.Kind + ":" + uv.String : "missing") + ")");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            void AssertDiagnostic(string label, string src, string expectedCode)
            {
                try
                {
                    var val = Validator.Validate(Parser.Parse(Lexer.Lex(src), reg), reg);
                    bool matched = false;
                    foreach (var d in val.Diagnostics)
                        if (d.Code == expectedCode) { matched = true; break; }
                    Check(matched, label + ": expected diagnostic " + expectedCode +
                        " (got count=" + val.Diagnostics.Count +
                        (val.Diagnostics.Count > 0 ? ", first=" + val.Diagnostics[0].Code : "") + ")");
                }
                catch (Exception ex)
                {
                    Check(false, label + ": threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            // Direct calls with numeric choice collisions.
            AssertNumericUniform("direct scroll wrap repeat without let",
                "search synth, filter\nsolid().scroll(wrap: repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("direct scroll wrap repeat shadowed by let",
                "search synth, filter\nlet repeat = 0\nsolid().scroll(wrap: repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("direct positional scroll wrap repeat shadowed by let",
                "search synth, filter\nlet repeat = 0\nsolid().scroll(0, 0, 1, 1, repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("direct scroll wrap repeat with shadowed namespace prefix",
                "search synth, filter\nlet filter = 99\nlet repeat = 0\nsolid().scroll(wrap: repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);

            // Calls stored in a let with numeric and string choice collisions.
            AssertNumericUniform("let-stored scroll wrap repeat shadowed by let",
                "search synth, filter\nlet repeat = 0\nlet t = scroll(wrap: repeat)\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("let-stored scroll wrap repeat survives later rebind",
                "search synth, filter\nlet repeat = 0\nlet t = scroll(wrap: repeat)\nlet repeat = 2\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("let-aliased op scroll wrap repeat shadowed by let",
                "search synth, filter\nlet t = scroll\nlet repeat = 0\nsolid().t(wrap: repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("let-partial scroll wrap repeat shadowed at call site",
                "search synth, filter\nlet fn = scroll(x: 1)\nlet repeat = 0\nsolid().fn(wrap: repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertStringUniform("let-stored text font serif shadowed by let",
                "search synth, filter\nlet serif = \"monospace\"\nlet t = text(text: serif, font: serif)\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.text", "font", "serif");
            AssertStringUniform("let-stored text non-choice param reads same-named let",
                "search synth, filter\nlet serif = \"monospace\"\nlet t = text(text: serif, font: serif)\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.text", "text", "monospace");
            AssertStringUniform("let-stored text justify right shadowed by let",
                "search synth, filter\nlet right = \"left\"\nlet t = text(justify: right)\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.text", "justify", "right");

            // Calls inside texture arguments (direct and stored in a let).
            AssertNumericUniform("texture-arg scroll wrap repeat shadowed by let",
                "search synth, filter, mixer\nlet repeat = 0\nsolid().blendMode(blendTex: solid().scroll(wrap: repeat)).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertNumericUniform("let-stored texture-arg scroll wrap repeat shadowed by let",
                "search synth, filter, mixer\nlet repeat = 0\nlet b = blendMode(blendTex: solid().scroll(wrap: repeat))\nsolid().b().write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertStringUniform("texture-arg text font serif shadowed by let",
                "search synth, filter, mixer\nlet serif = \"monospace\"\nsolid().blendMode(blendTex: solid().text(font: serif)).write(o0)\nrender(o0)\n",
                "filter.text", "font", "serif");

            // Enum-backed member parameters from the registry.
            AssertNumericUniform("member channel g shadowed by let",
                "search synth, filter\nlet g = 0\nsolid().channel(channel: g).write(o0)\nrender(o0)\n",
                "filter.channel", "channel", 1.0);
            AssertNumericUniform("member channel g shadowed by let and enum-head let",
                "search synth, filter\nlet channel = 99\nlet g = 0\nsolid().channel(channel: g).write(o0)\nrender(o0)\n",
                "filter.channel", "channel", 1.0);
            AssertNumericUniform("let-stored member palette mars shadowed by let",
                "search synth, filter\nlet mars = 0\nlet p = palette(index: mars)\nsolid().p().write(o0)\nrender(o0)\n",
                "filter.palette", "paletteIndex", 28.0);
            AssertNumericUniform("let-stored member osc2d square shadowed by let",
                "search synth, filter\nlet square = 0\nlet o = osc2d(oscType: square)\no().write(o0)\nrender(o0)\n",
                "synth.osc2d", "oscType", 4.0);

            // Choice names before a later same-named let do not trigger read-before-let.
            AssertNumericUniform("scroll wrap repeat before later let repeat",
                "search synth, filter\nsolid().scroll(wrap: repeat).write(o0)\nlet repeat = 0\nrender(o0)\n",
                "filter.scroll", "wrap", 1.0);
            AssertStringUniform("text font serif before later let serif",
                "search synth, filter\nsolid().text(font: serif).write(o0)\nlet serif = \"monospace\"\nrender(o0)\n",
                "filter.text", "font", "serif");

            // Ordinary variable references remain valid outside matching choice names.
            AssertNumericUniform("same-named let still resolves on non-choice x param",
                "search synth, filter\nlet repeat = 2\nsolid().scroll(x: repeat, wrap: repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "x", 2.0);
            AssertNumericUniform("same-named let still resolves on non-choice positional param",
                "search synth, filter\nlet repeat = 3\nsolid().scroll(repeat).write(o0)\nrender(o0)\n",
                "filter.scroll", "x", 3.0);
            AssertNumericUniform("non-choice let variable still resolves on choice param",
                "search synth, filter\nlet myWrap = 2\nsolid().scroll(wrap: myWrap).write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 2.0);
            AssertNumericUniform("non-choice let variable still resolves on stored call choice param",
                "search synth, filter\nlet myWrap = 2\nlet t = scroll(wrap: myWrap)\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.scroll", "wrap", 2.0);
            AssertStringUniform("non-choice let variable still resolves on stored text font param",
                "search synth, filter\nlet myFont = \"monospace\"\nlet t = text(font: myFont)\nsolid().t().write(o0)\nrender(o0)\n",
                "filter.text", "font", "monospace");

            // Undefined names remain diagnostic.
            AssertDiagnostic("undefined choice name on scroll wrap emits S003",
                "search synth, filter\nsolid().scroll(wrap: bogus).write(o0)\nrender(o0)\n",
                "S003");
            AssertDiagnostic("undefined choice name on text font emits S001",
                "search synth, filter\nsolid().text(font: bogus).write(o0)\nrender(o0)\n",
                "S001");
            AssertDiagnostic("choice name outside choice slot in let emits S003",
                "search synth, filter\nlet x = mirror\nsolid().scroll(wrap: x).write(o0)\nrender(o0)\n",
                "S003");
        }

        private static void CheckApprox(double actual, double expected, double tolerance, string label)
        {
            Check(Math.Abs(actual - expected) <= tolerance,
                label + " (expected " + expected + ", got " + actual + ")");
        }

        private static double PositiveModulo(double value, double modulus)
        {
            double remainder = value % modulus;
            return remainder < 0 ? remainder + modulus : remainder;
        }

        private static void CheckError(string source, string expected)
        {
            string message = null;
            try { ParseExpression(source); }
            catch (DslSyntaxError error) { message = error.Message; }
            Check(message == expected, "source-ordered diagnostic: " + source);
        }

        private static void Check(bool condition, string label)
        {
            if (condition) return;
            _failures++;
            Console.Error.WriteLine("FAIL: " + label);
        }
    }
}

using System.Diagnostics;
using Reloaded.Mod.Interfaces;
using p4g64.P5Controls64.Memory;

namespace p4g64.P5Controls64.Game;

public sealed record GameAddresses(
    nint ProcessedInput,
    nint MergedInputTarget,
    nint MenuSelectionRead,
    nint PersonaStateDispatcher,
    nint SkillStateDispatcher,
    nint CombinedBattleHook,
    nint AttackTargetInput,
    nint ActorAvailabilityHook,
    nint ActorOpacityHook,
    nint BattleWindowCloseHook,
    nint ActionStateHook,
    nint MergedInputWriter,
    nint SkillBaseInputReader,
    nint SpecialConfirmReader,
    nint RushStartMainGlyphCall,
    nint RushStartAttackGlyphCall,
    nint RushStartItemGlyphCall,
    nint RushStartSkillGlyphCall,
    nint RushStartTacticsGlyphCall,
    nint RushStopGlyphCall,
    nint SpecialConfirmGlyphCall,
    nint KeyboardGlyphCall,
    nint ControllerGlyphSelector,
    nint RushCombinedInputTest,
    nint RushPrimaryInputTest)
{
    public static GameAddresses Resolve(ModuleScanner scanner, ILogger logger, string prefix)
    {
        var timer = Stopwatch.StartNew();

        nint processedInput = scanner.ResolveDataRva(
            "Processed battle input", 0x1E3FD8E4);
        nint mergedInputTarget = scanner.ResolveDataRva(
            "Merged input target", 0x1E3FD660);

        nint menuSelection = scanner.ResolveRva(
            "Main/submenu selection reader",
            0x0FB7F6,
            [0x0F, 0xB7, 0x4B, 0x04, 0x44, 0x0F, 0xB7, 0xFF]);

        nint personaState = scanner.ResolveRva(
            "Persona state dispatcher",
            0x0ECE09,
            [0x0F, 0xB7, 0xF0, 0x8B, 0xCE, 0x83, 0xE9, 0x01]);

        nint skillState = scanner.ResolveRva(
            "Skill state dispatcher",
            0x0EA77E,
            [0x0F, 0xB7, 0xF8, 0x8B, 0xD7, 0x83, 0xEA, 0x01]);

        nint combinedBattle = scanner.ResolveRva(
            "Combined battle confirmation",
            0x0E90EF,
            [0x66, 0x83, 0xF8, 0x02, 0x0F, 0x85, 0x6D, 0xFF, 0xFF, 0xFF,
             0x48, 0x0F, 0xBF, 0x43, 0x04]);

        nint attackTarget = scanner.ResolveRva(
            "Attack target input reader",
            0x0EEBFF,
            [0x8B, 0x05, 0xDF, 0xEC, 0x30, 0x1E]);

        nint actorHook = scanner.ResolveRva(
            "Actor availability hook",
            0x099278,
            [0x80, 0xB8, 0xA2, 0x00, 0x00, 0x00, 0x00]);

        // Optional presentation feature: a mismatched site must not disable the controls.
        nint actorOpacityHook = 0;
        try
        {
            actorOpacityHook = scanner.ResolveRva(
                "Actor opacity update",
                0x0C9B49,
                [0x83, 0x8B, 0x98, 0x00, 0x00, 0x00, 0x04]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            logger.WriteLine($"{prefix} Active character visibility unavailable: {ex.Message}");
        }

        // Validate the native window lookup as well as the closing instruction.
        // A mismatched optional presentation hook must not disable battle controls.
        nint battleWindowCloseHook = 0;
        try
        {
            scanner.ResolveRva(
                "Battle window parent lookup",
                0x049DAD,
                [0x48, 0x8B, 0x82, 0xE8, 0x14, 0x00, 0x00,
                 0xBA, 0x06, 0x00, 0x00, 0x00, 0x48, 0x8B, 0x48, 0x48]);
            battleWindowCloseHook = scanner.ResolveRva(
                "Battle window closing animation",
                0x049DBD,
                [0x83, 0x89, 0xCC, 0x00, 0x00, 0x00, 0x01]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            logger.WriteLine($"{prefix} Battle window animation fix unavailable: {ex.Message}");
        }

        nint actionHook = scanner.ResolveRva(
            "Native action-state hook",
            0x05FC72,
            [0x66, 0x89, 0x5F, 0x0C, 0xC7, 0x47, 0x24, 0x00, 0x00, 0x00, 0x00]);

        nint mergedWriter = scanner.ResolveRva(
            "Merged input writer",
            0x505DF9,
            [0x44, 0x89, 0x0D, 0x60, 0x78, 0xEF, 0x1D]);

        nint skillBase = scanner.ResolveRva(
            "Base Skill input reader",
            0x0FB6FF,
            [0x8B, 0x0D, 0xDF, 0x21, 0x30, 0x1E]);

        nint specialConfirm = scanner.ResolveRva(
            "AOA/Follow-Up confirmation reader",
            0x0FD24D,
            [0x0F, 0xBA, 0xE0, 0x0D, 0x73, 0x07]);

        nint rushStartMainGlyphCall = scanner.ResolveRva(
            "Rush Start main-menu glyph render call",
            0x0E9B94,
            [0xE8, 0xE7, 0x0A, 0x17, 0x00]);

        nint rushStartAttackGlyphCall = scanner.ResolveRva(
            "Rush Start Attack glyph render call",
            0x0E9FB4,
            [0xE8, 0xC7, 0x06, 0x17, 0x00]);

        nint rushStartItemGlyphCall = scanner.ResolveRva(
            "Rush Start Item/Item Target glyph render call",
            0x0EB724,
            [0xE8, 0x17, 0xDE, 0x16, 0x00]);

        nint rushStartSkillGlyphCall = scanner.ResolveRva(
            "Rush Start Skill/Skill Target glyph render call",
            0x0EADD4,
            [0xE8, 0x67, 0xE7, 0x16, 0x00]);

        nint rushStartTacticsGlyphCall = scanner.ResolveRva(
            "Rush Start Tactics/Tactics Select glyph render call",
            0x0EBD9F,
            [0xE8, 0x9C, 0xD7, 0x16, 0x00]);

        nint rushStopGlyphCall = scanner.ResolveRva(
            "Rush Stop glyph render call",
            0x0F460E,
            [0xE8, 0x2D, 0x4F, 0x16, 0x00]);

        nint specialConfirmGlyphCall = scanner.ResolveRva(
            "AOA/Follow-Up glyph render call",
            0x0FD0A8,
            [0xE8, 0xD3, 0xD5, 0x15, 0x00]);

        nint keyboardGlyphCall = scanner.ResolveRva(
            "Keyboard prompt glyph construction call",
            0x259FCF,
            [0xE8, 0x7C, 0x07, 0x00, 0x00]);

        nint controllerGlyph = scanner.ResolveRva(
            "Controller prompt glyph selector",
            0x25A4BD,
            [0xF3, 0x0F, 0x10, 0x05, 0xEB, 0xA7, 0x70, 0x00]);

        nint rushCombinedInputTest = scanner.ResolveRva(
            "Rush combined Circle/Triangle input test",
            0x0AC0CB,
            [0xF7, 0x05, 0x0F, 0x18, 0x35, 0x1E, 0x00, 0x50, 0x00, 0x00]);

        nint rushPrimaryInputTest = scanner.ResolveRva(
            "Rush Triangle input test",
            0x0AC0E8,
            [0xF7, 0x05, 0xF2, 0x17, 0x35, 0x1E, 0x00, 0x10, 0x00, 0x00]);

        timer.Stop();
        logger.WriteLine(
            $"{prefix} Confirmed address map verified in {timer.ElapsedMilliseconds} ms:");
        logger.WriteLine($"{prefix}   ProcessedInput          = 0x{processedInput:X}");
        logger.WriteLine($"{prefix}   MergedInputTarget       = 0x{mergedInputTarget:X}");
        logger.WriteLine($"{prefix}   MenuSelectionRead       = 0x{menuSelection:X}");
        logger.WriteLine($"{prefix}   PersonaStateDispatcher  = 0x{personaState:X}");
        logger.WriteLine($"{prefix}   SkillStateDispatcher    = 0x{skillState:X}");
        logger.WriteLine($"{prefix}   CombinedBattleHook       = 0x{combinedBattle:X}");
        logger.WriteLine($"{prefix}   AttackTargetInput        = 0x{attackTarget:X}");
        logger.WriteLine($"{prefix}   ActorAvailabilityHook    = 0x{actorHook:X}");
        logger.WriteLine($"{prefix}   ActorOpacityHook         = 0x{actorOpacityHook:X}");
        logger.WriteLine($"{prefix}   BattleWindowCloseHook    = 0x{battleWindowCloseHook:X}");
        logger.WriteLine($"{prefix}   ActionStateHook          = 0x{actionHook:X}");
        logger.WriteLine($"{prefix}   MergedInputWriter        = 0x{mergedWriter:X}");
        logger.WriteLine($"{prefix}   SkillBaseInputReader     = 0x{skillBase:X}");
        logger.WriteLine($"{prefix}   SpecialConfirmReader     = 0x{specialConfirm:X}");
        logger.WriteLine($"{prefix}   RushStartMainGlyphCall   = 0x{rushStartMainGlyphCall:X}");
        logger.WriteLine($"{prefix}   RushStartAttackGlyphCall = 0x{rushStartAttackGlyphCall:X}");
        logger.WriteLine($"{prefix}   RushStartItemGlyphCall   = 0x{rushStartItemGlyphCall:X}");
        logger.WriteLine($"{prefix}   RushStartSkillGlyphCall  = 0x{rushStartSkillGlyphCall:X}");
        logger.WriteLine($"{prefix}   RushStartTacticsGlyphCall= 0x{rushStartTacticsGlyphCall:X}");
        logger.WriteLine($"{prefix}   RushStopGlyphCall        = 0x{rushStopGlyphCall:X}");
        logger.WriteLine($"{prefix}   SpecialConfirmGlyphCall  = 0x{specialConfirmGlyphCall:X}");
        logger.WriteLine($"{prefix}   KeyboardGlyphCall        = 0x{keyboardGlyphCall:X}");
        logger.WriteLine($"{prefix}   ControllerGlyphSelector = 0x{controllerGlyph:X}");
        logger.WriteLine($"{prefix}   RushCombinedInputTest    = 0x{rushCombinedInputTest:X}");
        logger.WriteLine($"{prefix}   RushPrimaryInputTest     = 0x{rushPrimaryInputTest:X}");

        return new GameAddresses(
            processedInput,
            mergedInputTarget,
            menuSelection,
            personaState,
            skillState,
            combinedBattle,
            attackTarget,
            actorHook,
            actorOpacityHook,
            battleWindowCloseHook,
            actionHook,
            mergedWriter,
            skillBase,
            specialConfirm,
            rushStartMainGlyphCall,
            rushStartAttackGlyphCall,
            rushStartItemGlyphCall,
            rushStartSkillGlyphCall,
            rushStartTacticsGlyphCall,
            rushStopGlyphCall,
            specialConfirmGlyphCall,
            keyboardGlyphCall,
            controllerGlyph,
            rushCombinedInputTest,
            rushPrimaryInputTest);
    }
}

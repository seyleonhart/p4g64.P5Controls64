using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using p4g64.P5Controls64.Template.Configuration;

namespace p4g64.P5Controls64.Configuration;
public class Config : Configurable<Config>
{
    [Category("Battle Prompts")]
    [DisplayName("All-Out Attack / Follow-Up Confirm")]
    [Description(
        "Persona 5 uses Triangle on controller and Tab on keyboard. " +
        "Persona 4 uses Cross on controller and Space on keyboard. " +
        "The glyph will change accordingly. " )]
    [DefaultValue(SpecialConfirmStyle.Persona5)]
    public SpecialConfirmStyle SpecialConfirmStyle { get; set; } = SpecialConfirmStyle.Persona5;
    [Category("Persona Switching")]
    [DisplayName("Persona Switching Rules")]
    [Description(
        "Persona 5 allows unlimited switching during the normal command phase and 1 More if a prior Persona switching wasn't done. " +
        "Persona 4 follows native Persona 4 Golden rules: One time switching allowed either before or after 1 More. " +
        "Infinite allows unrestricted Persona switching.")]
    [DefaultValue(PersonaSwitchRules.Persona5)]
    public PersonaSwitchRules PersonaSwitchRules { get; set; } = PersonaSwitchRules.Persona5;
    [Category("Battle Panel")]
    [DisplayName("Controller Glyphs")]
    [Description(
        "Select the controller glyphs used by the Attack panels. " + 
        "Switch swaps controller Square and Triangle commands in battle for controller, " + 
        "use it with Nintendo layout on Steam.")]
    [DefaultValue(PanelControllerStyle.PS4)]
    public PanelControllerStyle PanelControllerStyle { get; set; } =
        PanelControllerStyle.PS4;
    [Category("Battle Presentation")]
    [DisplayName("Show Active Character")]
    [Description("Keeps the active character visible during targeting while retaining the original battle camera.")]
    [DefaultValue(true)]
    public bool ShowActiveCharacter { get; set; } = true;

    [Category("Diagnostics")]
    [DisplayName("Debug Logging")]
    [Description("Log Input Library events, device-specific command mapping, and Persona-policy decisions.")]
    [DefaultValue(false)]
    public bool DebugLogging { get; set; }
}

public enum SpecialConfirmStyle
{
    [Display(Name = "Persona 5")]
    Persona5,

    [Display(Name = "Persona 4")]
    Persona4,
}

public enum PersonaSwitchRules
{
    [Display(Name = "Persona 5")]
    Persona5,

    [Display(Name = "Persona 4")]
    Persona4,
    [Display(Name = "Infinite")]
    Infinite,
}

public enum PanelControllerStyle
{
    [Display(Name = "Xbox")]
    Xbox = 1,

    [Display(Name = "Xbox 360")]
    Xbox360 = 2,

    [Display(Name = "PS4")]
    PS4 = 0,

    [Display(Name = "PS5")]
    PS5 = 3,

    [Display(Name = "Switch")]
    Switch = 4,

    [Display(Name = "Steam")]
    Steam = 5,
}

public class ConfiguratorMixin : ConfiguratorMixinBase
{
    //
}

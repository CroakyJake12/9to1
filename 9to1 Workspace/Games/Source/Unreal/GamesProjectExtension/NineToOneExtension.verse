# 9to1 Games — UE6 project extension component runtime.
#
# Deployed into each canonical project's content plugin (Content/NineToOneExtension.verse) by
# the 9to1 UE6 project scaffold. These are ordinary Verse-authored Scene Graph components that
# mirror the configurable properties and runtime state of representative shared 9to1 component
# definitions so canonical entities materialised into Unreal Engine 6 carry real engine-side
# capability state and simulation behaviour in Play-In-Editor, alongside the shared canonical
# runtime. The shared definitions remain the single authoring source; this file is the modular
# engine-side implementation for the capabilities it covers and may be extended by projects.

using { /Verse.org }
using { /Verse.org/Native }
using { /Verse.org/SceneGraph }
using { /Verse.org/Simulation }

# --------------------------------------------------------------------------------------------
# 9to1.combat.health
# --------------------------------------------------------------------------------------------
nine_to_one_health_component<public> := class<final_super>(component):
    @editable var MaxHealth<public>:float = 100.0
    @editable var StartingHealth<public>:float = 100.0
    @editable var RegenerationPerSecond<public>:float = 0.0
    @editable var RegenerationDelay<public>:float = 5.0
    @editable var Invulnerable<public>:logic = false
    var CurrentHealth<public>:float = 100.0
    var TimeSinceDamage<public>:float = 0.0
    var IsAlive<public>:logic = true

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        if (StartingHealth > 0.0):
            set CurrentHealth = StartingHealth
        else:
            set CurrentHealth = MaxHealth
        set TimeSinceDamage = 0.0
        if (CurrentHealth > 0.0):
            set IsAlive = true
        else:
            set IsAlive = false
        Print("9to1 Health component simulating: MaxHealth={MaxHealth} CurrentHealth={CurrentHealth}")

    OnSimulate<override>()<suspends>:void =
        loop:
            Sleep(1.0)
            set TimeSinceDamage += 1.0
            if (IsAlive?):
                if (CurrentHealth < MaxHealth):
                    if (RegenerationPerSecond > 0.0):
                        if (TimeSinceDamage >= RegenerationDelay):
                            set CurrentHealth += RegenerationPerSecond
                            if (CurrentHealth > MaxHealth):
                                set CurrentHealth = MaxHealth
                            Print("9to1 Health regenerated: CurrentHealth={CurrentHealth}")

    Damage<public>(Amount:float):logic =
        if (Invulnerable?):
            false
        else:
            if (IsAlive?):
                if (Amount > 0.0):
                    set TimeSinceDamage = 0.0
                    set CurrentHealth -= Amount
                    if (CurrentHealth <= 0.0):
                        set CurrentHealth = 0.0
                        set IsAlive = false
                        Print("9to1 Health died after {Amount} damage")
                    else:
                        Print("9to1 Health damaged: CurrentHealth={CurrentHealth}")
                    true
                else:
                    false
            else:
                false

    Heal<public>(Amount:float):float =
        if (IsAlive?):
            if (Amount > 0.0):
                set CurrentHealth += Amount
                if (CurrentHealth > MaxHealth):
                    set CurrentHealth = MaxHealth
                Print("9to1 Health healed: CurrentHealth={CurrentHealth}")
        CurrentHealth

# --------------------------------------------------------------------------------------------
# 9to1.combat.shield
# --------------------------------------------------------------------------------------------
nine_to_one_shield_component<public> := class<final_super>(component):
    @editable var MaxShield<public>:float = 50.0
    @editable var StartingShield<public>:float = 50.0
    @editable var RechargePerSecond<public>:float = 15.0
    @editable var RechargeDelay<public>:float = 4.0
    var CurrentShield<public>:float = 50.0
    var TimeSinceAbsorb<public>:float = 0.0
    var Depleted<public>:logic = false

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        set CurrentShield = StartingShield
        if (CurrentShield > MaxShield):
            set CurrentShield = MaxShield
        if (CurrentShield <= 0.0):
            set Depleted = true
        else:
            set Depleted = false
        Print("9to1 Shield component simulating: MaxShield={MaxShield} CurrentShield={CurrentShield}")

    OnSimulate<override>()<suspends>:void =
        loop:
            Sleep(1.0)
            set TimeSinceAbsorb += 1.0
            if (CurrentShield < MaxShield):
                if (RechargePerSecond > 0.0):
                    if (TimeSinceAbsorb >= RechargeDelay):
                        set CurrentShield += RechargePerSecond
                        if (CurrentShield > MaxShield):
                            set CurrentShield = MaxShield
                        set Depleted = false
                        Print("9to1 Shield recharged: CurrentShield={CurrentShield}")

    Absorb<public>(Amount:float):float =
        if (Amount > 0.0):
            set TimeSinceAbsorb = 0.0
            set CurrentShield -= Amount
            if (CurrentShield <= 0.0):
                set CurrentShield = 0.0
                set Depleted = true
                Print("9to1 Shield depleted")
            else:
                Print("9to1 Shield absorbed damage: CurrentShield={CurrentShield}")
        CurrentShield

# --------------------------------------------------------------------------------------------
# 9to1.combat.hitscan-weapon
# --------------------------------------------------------------------------------------------
nine_to_one_hitscan_weapon_component<public> := class<final_super>(component):
    @editable var Enabled<public>:logic = true
    @editable var FireMode<public>:string = "Automatic"
    @editable var FireRate<public>:float = 8.0
    @editable var MaximumRange<public>:float = 10000.0
    @editable var MagazineSize<public>:int = 30
    @editable var StartingAmmunition<public>:int = 30
    @editable var InfiniteAmmunition<public>:logic = false
    @editable var ReloadDuration<public>:float = 2.0
    @editable var AutomaticReload<public>:logic = true
    @editable var DefaultDamage<public>:float = 25.0
    @editable var BurstCount<public>:int = 3
    @editable var BurstInterval<public>:float = 0.08
    @editable var BurstCooldown<public>:float = 0.35
    @editable var HipFireSpread<public>:float = 2.0
    @editable var AdsSpread<public>:float = 0.5
    @editable var MovementSpread<public>:float = 1.5
    @editable var FirstShotAccuracy<public>:float = 0.4
    @editable var RecoilBehaviour<public>:string = "Pattern"
    @editable var RecoilRecoveryRate<public>:float = 6.0
    var Ammunition<public>:int = 30
    var IsReloading<public>:logic = false
    var ReloadRemaining<public>:float = 0.0
    var IsAiming<public>:logic = false
    var IsFiring<public>:logic = false
    var CurrentSpread<public>:float = 2.0
    var ShotIndex<public>:int = 0
    var RecoilOffset<public>:float = 0.0

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        set Ammunition = StartingAmmunition
        if (Ammunition > MagazineSize):
            set Ammunition = MagazineSize
        set IsReloading = false
        set ReloadRemaining = 0.0
        set IsAiming = false
        set IsFiring = false
        set ShotIndex = 0
        set RecoilOffset = 0.0
        set CurrentSpread = HipFireSpread
        Print("9to1 Hitscan_Weapon component simulating: Ammunition={Ammunition} MagazineSize={MagazineSize}")

    Fire<public>():logic =
        if (Enabled?):
            if (IsReloading?):
                false
            else:
                if (Ammunition > 0):
                    if (InfiniteAmmunition?):
                        set ShotIndex += 1
                        set RecoilOffset += 0.5
                        true
                    else:
                        set Ammunition -= 1
                        set ShotIndex += 1
                        set RecoilOffset += 0.5
                        Print("9to1 Hitscan_Weapon fired: Ammunition={Ammunition} ShotIndex={ShotIndex}")
                        if (Ammunition <= 0):
                            if (AutomaticReload?):
                                set IsReloading = true
                                set ReloadRemaining = ReloadDuration
                        true
                else:
                    false
        else:
            false

    Aim<public>():logic =
        if (Enabled?):
            set IsAiming = true
            set CurrentSpread = AdsSpread
            true
        else:
            false

    ReleaseAim<public>():logic =
        set IsAiming = false
        set CurrentSpread = HipFireSpread
        true

    Reload<public>():logic =
        if (Enabled?):
            if (IsReloading?):
                false
            else:
                if (Ammunition >= MagazineSize):
                    false
                else:
                    set IsReloading = true
                    set ReloadRemaining = ReloadDuration
                    Print("9to1 Hitscan_Weapon reload started: ReloadDuration={ReloadDuration}")
                    true
        else:
            false

    OnSimulate<override>()<suspends>:void =
        loop:
            Sleep(0.25)
            if (IsReloading?):
                set ReloadRemaining -= 0.25
                if (ReloadRemaining <= 0.0):
                    set ReloadRemaining = 0.0
                    set IsReloading = false
                    set Ammunition = MagazineSize
                    Print("9to1 Hitscan_Weapon reload complete: Ammunition={Ammunition}")

# --------------------------------------------------------------------------------------------
# 9to1.utilities.timer
# --------------------------------------------------------------------------------------------
nine_to_one_timer_component<public> := class<final_super>(component):
    @editable var Duration<public>:float = 5.0
    @editable var AutoStart<public>:logic = false
    @editable var Repeat<public>:logic = false
    @editable var RepeatCount<public>:int = 0
    @editable var TimeScale<public>:float = 1.0
    var Running<public>:logic = false
    var Remaining<public>:float = 0.0
    var CompletedCount<public>:int = 0

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        set Remaining = Duration
        set CompletedCount = 0
        if (AutoStart?):
            set Running = true
        else:
            set Running = false
        Print("9to1 Timer component simulating: Duration={Duration}")

    OnSimulate<override>()<suspends>:void =
        loop:
            Sleep(0.5)
            if (Running?):
                if (TimeScale > 0.0):
                    set Remaining -= 0.5 * TimeScale
                    if (Remaining <= 0.0):
                        set CompletedCount += 1
                        Print("9to1 Timer completed interval {CompletedCount}")
                        if (Repeat?):
                            if (RepeatCount > 0):
                                if (CompletedCount < RepeatCount):
                                    set Remaining = Duration
                                else:
                                    set Remaining = 0.0
                                    set Running = false
                            else:
                                set Remaining = Duration
                        else:
                            set Remaining = 0.0
                            set Running = false

    Start<public>():logic =
        set Remaining = Duration
        set Running = true
        true

    Stop<public>():logic =
        set Running = false
        true

    Reset<public>():logic =
        set Remaining = Duration
        set CompletedCount = 0
        true

# --------------------------------------------------------------------------------------------
# 9to1.ui.reticle
# --------------------------------------------------------------------------------------------
nine_to_one_reticle_component<public> := class<final_super>(component):
    @editable var Visible<public>:logic = true
    @editable var HipSpread<public>:float = 24.0
    @editable var AdsSpread<public>:float = 8.0
    @editable var MovementSpread<public>:float = 10.0
    @editable var HitMarkerDuration<public>:float = 0.2
    var Aiming<public>:logic = false
    var CurrentSpread<public>:float = 24.0
    var HitMarkerActive<public>:logic = false

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        set CurrentSpread = HipSpread
        set HitMarkerActive = false
        set Aiming = false
        Print("9to1 Reticle component simulating: HipSpread={HipSpread}")

    Show<public>():logic =
        set Visible = true
        true

    Hide<public>():logic =
        set Visible = false
        true

    ShowHitMarker<public>():logic =
        set HitMarkerActive = true
        Print("9to1 Reticle hit marker shown")
        true

# --------------------------------------------------------------------------------------------
# 9to1.camera.camera
# --------------------------------------------------------------------------------------------
nine_to_one_camera_component<public> := class<final_super>(component):
    @editable var FieldOfView<public>:float = 90.0
    @editable var MinimumFieldOfView<public>:float = 20.0
    @editable var MaximumFieldOfView<public>:float = 120.0
    @editable var Zoom<public>:float = 1.0
    @editable var NearClip<public>:float = 10.0
    @editable var FarClip<public>:float = 100000.0
    @editable var RecoilRecovery<public>:float = 8.0
    @editable var ShakeIntensity<public>:float = 0.0
    @editable var ShakeRemaining<public>:float = 0.0
    var CurrentFieldOfView<public>:float = 90.0

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        set CurrentFieldOfView = FieldOfView
        Print("9to1 Camera component simulating: FieldOfView={FieldOfView} Zoom={Zoom}")

    SetFieldOfView<public>(Value:float):logic =
        if (Value >= MinimumFieldOfView):
            if (Value <= MaximumFieldOfView):
                set FieldOfView = Value
                set CurrentFieldOfView = Value
                Print("9to1 Camera field of view set: {CurrentFieldOfView}")
                true
            else:
                false
        else:
            false

# --------------------------------------------------------------------------------------------
# 9to1.animation.player
# --------------------------------------------------------------------------------------------
nine_to_one_animation_component<public> := class<final_super>(component):
    @editable var Speed<public>:float = 1.0
    @editable var Loop<public>:logic = false
    @editable var DefaultCueDuration<public>:float = 1.0
    var CurrentCue<public>:string = ""
    var Playing<public>:logic = false
    var Paused<public>:logic = false
    var CurrentTime<public>:float = 0.0

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        Print("9to1 Animation component simulating: Speed={Speed} DefaultCueDuration={DefaultCueDuration}")

    Play<public>(Cue:string):logic =
        set CurrentCue = Cue
        set Playing = true
        set Paused = false
        set CurrentTime = 0.0
        Print("9to1 Animation played cue {Cue}")
        true

    Stop<public>():logic =
        set Playing = false
        set Paused = false
        set CurrentCue = ""
        true

    Pause<public>():logic =
        if (Playing?):
            set Paused = true
            true
        else:
            false

    Resume<public>():logic =
        if (Playing?):
            set Paused = false
            true
        else:
            false

# --------------------------------------------------------------------------------------------
# 9to1.sound.player
# --------------------------------------------------------------------------------------------
nine_to_one_sound_component<public> := class<final_super>(component):
    @editable var Volume<public>:float = 1.0
    @editable var Pitch<public>:float = 1.0
    @editable var Loop<public>:logic = false
    @editable var Spatialized<public>:logic = true
    @editable var AttenuationRadius<public>:float = 2500.0
    var IsPlaying<public>:logic = false

    OnBeginSimulation<override>():void =
        (super:)OnBeginSimulation()
        set IsPlaying = false
        Print("9to1 Sound component simulating: Volume={Volume} Pitch={Pitch}")

    Play<public>(Cue:string):logic =
        set IsPlaying = true
        Print("9to1 Sound played cue {Cue} at Volume={Volume}")
        true

    Stop<public>():logic =
        set IsPlaying = false
        true

// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using LPChat.Core;

namespace LPChat;

// Who is around us, and where from our point of view. Game thread only. What the game doesn't have at the moment is a
// null and never an error.
public sealed partial class GameReader
{
    private const int RelationsRest = 2000; // ms
    private const float OverHeight = 0.2f; // yalms

    // closer than this somebody is heard more and more from the middle, see PointOfView
    private const float CentreYalms = 4;

    // where in the game's list of objects the last Nearby saw everybody
    private readonly Dictionary<string, int> indexes = [];
    private readonly Dictionary<string, Vector2> headPoints = [];
    private Dictionary<string, Relation> relations = [];
    private long nextRelations;

    /// <summary>
    /// Everybody else our game shows, as Name@World. Every answer is a dictionary of its own, because the audio thread
    /// still reads the last one.
    /// </summary>
    public IReadOnlyDictionary<string, Nearby> Nearby()
    {
        // about as many as a moment ago, so it seldom has to grow
        var found = new Dictionary<string, Nearby>(indexes.Count);
        indexes.Clear();
        if (objects.LocalPlayer is not { } me)
            return found;
        var now = Environment.TickCount64;
        if (now >= nextRelations)
            (relations, nextRelations) = (ReadRelations(me), now + RelationsRest);
        var (self, ahead, inHouse) = (me.Position, Ahead, InHouse);
        // Not the whole list of objects: behind the people it has copies of them that only this PC knows, for group
        // pose and for windows that show a character, and those stand anywhere.
        foreach (var shown in objects.PlayerObjects)
        {
            if (
                shown is not IPlayerCharacter character
                || character.Address == me.Address
                || !character.HomeWorld.IsValid
            )
                continue;
            var nearby = PointOfView.Of(self, character.Position, ahead, CentreYalms);
            if (!float.IsFinite(nearby.Distance))
                continue; // without a real place there is no distance either, and it would go into the loudness
            var name = NameOf(character);
            if (
                found.TryAdd(
                    name,
                    nearby with
                    {
                        Relation = relations.GetValueOrDefault(name),
                        Dead = LiesDead(character),
                        InAir = inHouse && IsInAir(character),
                    }
                )
            )
                indexes[name] = character.ObjectIndex;
        }
        return found;
    }

    /// <summary>
    /// Where we are in the zone. Null while loading, because we may already stand in the next zone while the plugin
    /// still believes to be in the last one.
    /// </summary>
    public Vector3? Position => Loading ? null : objects.LocalPlayer?.Position;

    /// <summary>Whether our own character lies dead.</summary>
    public bool Dead => objects.LocalPlayer is { } me && LiesDead(me);

    /// <summary>Whether our own character jumps or falls. Only asked in a house, as for the others.</summary>
    public bool InAir => InHouse && objects.LocalPlayer is { } me && IsInAir(me);

    /// <summary>
    /// By the game's own answer. After a patch ClientStructs may miss that function, and calling it then can end the
    /// game.
    /// </summary>
    private static unsafe bool IsInAir(IPlayerCharacter p) =>
        Character.MemberFunctionPointers.IsJumping != null && ((Character*)p.Address)->IsJumping();

    /// <summary>We are in the rooms of a house, an apartment included.</summary>
    private static unsafe bool InHouse
    {
        get
        {
            var housing = HousingManager.StaticAddressPointers.ppInstance == null ? null : HousingManager.Instance();
            return housing != null && housing->IndoorTerritory != null;
        }
    }

    /// <summary>
    /// The game's own answer and the health change at slightly different moments when somebody is raised. In doubt a
    /// person is alive, and heard.
    /// </summary>
    private static bool LiesDead(IPlayerCharacter p) => p.IsDead && p.CurrentHp == 0;

    /// <summary>
    /// The level direction the camera looks, one yalm long, or null when there is none. It comes from the matrix the
    /// picture itself is drawn with: whoever stands to the right of us in the picture is heard on the right.
    /// </summary>
    private static Vector3? Ahead => ToPicture is { } picture ? PointOfView.Ahead(picture) : null;

    /// <summary>
    /// What the rings need in this frame, or null while the picture shows something else than us in the world. While
    /// loading there is no <see cref="Position"/>.
    /// </summary>
    public FloorView? Floor() =>
        !InCutscene
        && !client.IsGPosing
        && Position is { } feet
        && ToPicture is { } picture
        && PictureSize is { } size
            ? new(feet, picture, ImGui.GetMainViewport().Pos, size)
            : null;

    /// <summary>
    /// For each of these names the point on the screen over their head. Who isn't here, or whose head isn't on the
    /// screen, is missing. The answer is always the same dictionary, and only good until the next question.
    /// </summary>
    public IReadOnlyDictionary<string, Vector2> Heads(IReadOnlyCollection<string> names)
    {
        headPoints.Clear();
        if (ToPicture == null || PictureSize == null)
            return headPoints; // then there is no picture to find a point in, and Dalamud isn't asked to
        var me = CharacterName();
        foreach (var name in names)
            if (
                (name == me ? objects.LocalPlayer : StillThere(name)) is { } p
                && gui.WorldToScreen(OverHead(p), out var point)
            )
                headPoints[name] = point;
        return headPoints;
    }

    // What the game's collision says a surface does: it stops a click, it stops the camera, or it sounds like something
    // when somebody walks on it. That is so for walls and floors, and for nearly all furniture and other things. A
    // surface that does none of it only stops whoever walks: a wall that nobody sees. In a house it can also be there
    // to hang something on, which is all that a few partitions say.
    private const int StopsClicks = 0x4000;
    private const int StopsCamera = 0x1000;
    private const int Sounds = 0xff;
    private const int ForHanging = 0x100000;
    private const ulong Water = 0x800;
    private const float Before = 0.25f; // yalms: whatever is this close to a head doesn't hide it

    /// <summary>
    /// Whether something stands between the camera and somebody's head, by the game's own collision, or somebody else
    /// does. What has no collision, like a curtain, hides nobody. Null: the game doesn't say, or they aren't here.
    /// </summary>
    public bool? Covered(string name)
    {
        if (
            ToPicture is not { } picture
            || PointOfView.Eye(picture) is not { } eye
            || (name == CharacterName() ? objects.LocalPlayer : StillThere(name)) is not { } p
        )
            return null;
        // the top of the head, because the spot for the name can be in a low ceiling
        var head = OverHead(p) - new Vector3(0, OverHeight, 0);
        var way = head - eye;
        var far = way.Length();
        if (!(far > Before))
            return false;
        far -= Before;
        return Reach(eye, eye + Vector3.Normalize(way) * far) is not { } free
            ? null
            : free < far || SomebodyIsBetween(eye, head, p);
    }

    /// <summary>
    /// How far one can see on this way before something stands in it, by the game's own collision, or all of it. Null:
    /// the game doesn't say.
    /// </summary>
    public unsafe float? Reach(Vector3 from, Vector3 to)
    {
        // the addresses themselves, for the same reason as below
        var game = Framework.StaticAddressPointers.ppInstance == null ? null : Framework.Instance();
        if (
            game == null
            || game->BGCollisionModule == null
            || BGCollisionModule.MemberFunctionPointers.RaycastMaterialFilter == null
        )
            return null;
        var way = to - from;
        var far = way.Length();
        if (!(far > 0))
            return 0;
        way /= far;
        // one of these is enough, which is what the second number says. Each number is two of these
        var surfaces = stackalloc int[] { StopsClicks | StopsCamera | Sounds | (InHouse ? ForHanging : 0), 0, 0, 0 };
        RaycastHit hit = default;
        return
            game->BGCollisionModule->RaycastMaterialFilter(&hit, &from, &way, far, 1, surfaces)
            && (hit.Material & Water) == 0
            && Vector3.Distance(from, hit.Point) is var at
            && at < far
            ? at
            : far;
    }

    /// <summary>
    /// Whether anybody the game draws stands between the camera and the head of this one, we ourselves as well.
    /// </summary>
    private unsafe bool SomebodyIsBetween(Vector3 eye, Vector3 head, IPlayerCharacter whose)
    {
        foreach (var other in objects.PlayerObjects)
        {
            if (other is not IPlayerCharacter p || p.Address == whose.Address || !Body.MayHide(eye, head, p.Position))
                continue;
            var drawn = ((GameObject*)p.Address)->DrawObject;
            if (
                drawn != null
                && drawn->IsVisible
                && Body.Hides(eye, head, p.Position, OverHead(p).Y - OverHeight - p.Position.Y)
            )
                return true;
        }
        return false;
    }

    /// <summary>
    /// Looks only where the last Nearby saw them. Somebody else can have that place in the list by now, so the name has
    /// to be the same.
    /// </summary>
    private IPlayerCharacter? StillThere(string name) =>
        indexes.TryGetValue(name, out var index) && objects[index] is IPlayerCharacter p && NameOf(p) == name
            ? p
            : null;

    /// <summary>
    /// Where the game puts the lower edge of a nameplate. For somebody without a model, as while they still load, it is
    /// a little above their height. The same if ClientStructs doesn't find the function after a patch, because calling
    /// it then can end the whole game.
    /// </summary>
    private static unsafe Vector3 OverHead(IPlayerCharacter p)
    {
        var body = (GameObject*)p.Address;
        if (GameObject.MemberFunctionPointers.GetNamePlateWorldPosition == null || body->DrawObject == null)
            return p.Position + new Vector3(0, body->Height + OverHeight, 0);
        // the game's own kind: it is longer than ours, and what the game writes has to fit
        FFXIVClientStructs.FFXIV.Common.Math.Vector3 point = default;
        body->GetNamePlateWorldPosition(&point);
        return point;
    }

    /// <summary>
    /// The matrix from the world to the picture, or null without a camera. Here and below the address itself is read,
    /// because Instance() throws if ClientStructs hasn't found it after a patch. Without a direction voices only lose
    /// their side, but with an error they would fall silent.
    /// </summary>
    private static unsafe Matrix4x4? ToPicture
    {
        get
        {
            var control = Control.StaticAddressPointers.pInstance;
            return control == null || control->CameraManager.Camera == null ? null : control->ViewProjectionMatrix;
        }
    }

    /// <summary>The size of the picture in pixels, or null when there is none.</summary>
    private static unsafe Vector2? PictureSize
    {
        get
        {
            var at = Device.StaticAddressPointers.ppInstance;
            var device = at == null ? null : *at;
            return device == null || device->Width == 0 || device->Height == 0
                ? null
                : new(device->Width, device->Height);
        }
    }
}

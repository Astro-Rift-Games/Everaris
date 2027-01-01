#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Tests.PlayMode.Presentation
{
    /// <summary>Clicks an item cell while modifier keys are held on the current keyboard.</summary>
    internal static class ItemGestureInput
    {
        public static void ShiftClick(RaidInventorySlotView cell) => LeftClick(cell, Key.LeftShift);
        public static void CtrlClick(RaidInventorySlotView cell) => LeftClick(cell, Key.LeftCtrl);
        public static void AltClick(RaidInventorySlotView cell) => LeftClick(cell, Key.LeftAlt);

        public static void LeftClick(RaidInventorySlotView cell, params Key[] held)
        {
            using (Hold(held)) Click(cell, PointerEventData.InputButton.Left);
        }

        public static void RightClick(RaidInventorySlotView cell) => Click(cell, PointerEventData.InputButton.Right);

        public static void Click(RaidInventorySlotView cell, PointerEventData.InputButton button) =>
            cell.OnPointerClick(new PointerEventData(null) { button = button });

        public static IDisposable Hold(params Key[] keys) => new HeldKeys(keys);

        private sealed class HeldKeys : IDisposable
        {
            private readonly Keyboard _keyboard;
            private readonly bool _isVirtual;

            public HeldKeys(Key[] keys)
            {
                // Adding or removing a device re-resolves every enabled action, and the states left over from runner-backed tests
                // then fail inside the next InputTestFixture. A virtual keyboard is only for a machine without one.
                _keyboard = Keyboard.current;
                _isVirtual = _keyboard == null;
                if (_isVirtual) _keyboard = InputSystem.AddDevice<Keyboard>();
                Press(keys);
            }

            public void Dispose()
            {
                Press();
                if (_isVirtual) InputSystem.RemoveDevice(_keyboard);
            }

            private void Press(params Key[] keys)
            {
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState(keys));
                InputSystem.Update();
            }
        }
    }
}
#endif

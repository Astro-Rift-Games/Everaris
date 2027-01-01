#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Tests.EditMode.Presentation
{
    public sealed class ControlsReferenceTests
    {
        private const string ActionsPath = "Assets/Input/PlayerInputActions.inputactions";

        private InputActionAsset _actions;

        [SetUp]
        public void SetUp() =>
            _actions = Object.Instantiate(AssetDatabase.LoadAssetAtPath<InputActionAsset>(ActionsPath));

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_actions);

        [TestCase("Moverse", "W A S D")]
        [TestCase("Apuntar", "Ratón")]
        [TestCase("Correr", "Shift izq. mantener")]
        [TestCase("Atacar con la mano principal", "Clic izq.")]
        [TestCase("Mano secundaria o bloquear", "Clic der.")]
        [TestCase("Usar Set A", "Rueda arriba")]
        [TestCase("Usar Set B", "Rueda abajo")]
        [TestCase("Habilidad 1 / 2", "Q E")]
        [TestCase("Usar Quick Slot", "1 a 4")]
        [TestCase("Interactuar", "F")]
        [TestCase("Reanimar a un aliado", "F mantener")]
        [TestCase("Ver todas las acciones", "Clic der.")]
        [TestCase("Mover al otro panel", "Shift + clic")]
        [TestCase("Equipar, desequipar o usar", "Ctrl + clic")]
        [TestCase("Dividir el stack", "Alt + clic")]
        [TestCase("Asignar a un Quick Slot", "Cursor + 1 a 4")]
        [TestCase("Mover a un lugar exacto", "Arrastrar")]
        [TestCase("Soltar al suelo (incursión)", "Arrastrar afuera")]
        [TestCase("Inventario", "Tab")]
        [TestCase("Atributos (pueblo)", "C")]
        [TestCase("Cerrar o abrir el menú", "Esc")]
        public void Entry_ShowsTheKeysOfItsAction(string description, string expected)
        {
            ControlReferenceEntry entry = Entries().SingleOrDefault(e => e.Description == description);

            Assert.That(entry, Is.Not.Null, description);
            Assert.That(string.Join(" ", entry.Tokens.Select(t => t.Text)), Is.EqualTo(expected));
        }

        [Test]
        public void Sections_AreCombatInventoryAndScreens()
        {
            Assert.That(
                ControlsReference.Build(_actions).Select(s => s.Title),
                Is.EqualTo(new[] { "Movimiento y combate", "Inventario", "Pantallas" }));
        }

        /// <summary>A new or rebound action must reach the screen; a fixed text would fail here.</summary>
        [Test]
        public void EveryAction_ShowsItsCurrentBinding()
        {
            var missing = new List<string>();
            foreach (InputAction action in _actions)
            {
                // The Quick Slots are shown as the range from the first one to the last one.
                if (action.name is "QuickSlot2" or "QuickSlot3") continue;
                int index = action.bindings.IndexOf(b => !b.isComposite);
                action.ApplyBindingOverride(index, "<Keyboard>/f12");
                bool shown = Entries().SelectMany(e => e.Tokens).Any(t => t.IsKey && t.Text == "F12");
                action.RemoveBindingOverride(index);
                if (!shown) missing.Add(action.name);
            }

            Assert.That(missing, Is.Empty);
        }

        [Test]
        public void Joiners_AreNotDrawnAsKeys()
        {
            ControlReferenceEntry split = Entries().Single(e => e.Description == "Dividir el stack");

            Assert.That(split.Tokens.Select(t => t.IsKey), Is.EqualTo(new[] { true, false, true }));
        }

        private IEnumerable<ControlReferenceEntry> Entries() =>
            ControlsReference.Build(_actions).SelectMany(s => s.Entries);
    }
}
#endif

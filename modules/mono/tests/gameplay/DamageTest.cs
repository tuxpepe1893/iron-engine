using Godot;
using Iron.Gameplay;
using System;
using System.Collections.Generic;
using Damageable = Iron.Gameplay.Component.IDamageable;

public partial class DamageTest : Node
{
    private sealed class Hit : DamageInfo
    {
        public int Sequence { get; init; }
    }

    private partial class HealthPool : Component, Damageable
    {
        public float MaxHealth => 100;
        public float Health { get; set; } = 100;
        public float MaxArmour => 20;
        public float Armour { get; set; }
        public int Calls;
        public DamageInfo Last;
        public bool HandleTrace;

        public bool OnTraceAttack(in DamageInfo hit)
        {
            hit.Damage *= 2;
            return HandleTrace;
        }

        public void OnDamage(in DamageInfo damage)
        {
            Calls++;
            Last = damage;
            float absorbed = Math.Min(Armour, damage.Damage);
            Armour -= absorbed;
            Health -= damage.Damage - absorbed;
        }
    }

    private partial class Forwarder : Component, Damageable
    {
        public int Calls;
        public void OnDamage(in DamageInfo damage) => Calls++;
    }

    private partial class Events : Component, Damageable.IEvents
    {
        public readonly List<string> Order = new();
        public bool CancelHit, CancelDeath, SuppressRagdoll;
        public Damageable.DeathEvent Death;
        public Component RemoveOnHit;

        public void OnDamaging(Damageable.DamageEvent e)
        {
            Order.Add("before");
            e.Cancelled = CancelHit;
            e.AcceptedDamage *= 0.5f;
            e.Instigator = GameObject;
            RemoveOnHit?.Destroy();
        }

        public void OnDamaged(Damageable.DamageEvent e)
        {
            Order.Add("after");
            e.AcceptedDamage = 0;
            e.Instigator = null;
        }

        public void OnDying(Damageable.DyingEvent e)
        {
            Order.Add("dying");
            e.Cancelled = CancelDeath;
            e.CreateRagdoll = !SuppressRagdoll;
        }

        public void OnDied(Damageable.DeathEvent e)
        {
            Order.Add("died");
            Death = e;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var victim = new Node3D();
            var hitbox = new Node3D();
            var sibling = new Node3D();
            AddChild(victim);
            AddChild(sibling);
            victim.AddChild(hitbox);
            var forwarder = victim.AddComponent<Forwarder>();
            var health = victim.AddComponent<HealthPool>();
            var retired = victim.AddComponent<Forwarder>();
            var hidden = hitbox.AddComponent<HealthPool>(false);
            var other = sibling.AddComponent<HealthPool>();
            var events = sibling.AddComponent<Events>();
            events.RemoveOnHit = retired;
            var hit = new Hit
            {
                Damage = 20, Attacker = this, Weapon = sibling, Hitbox = hitbox, Sequence = 42,
                Position = Vector3.Up, Normal = Vector3.Back, Impulse = Vector3.Right,
                ImpulseOnDeath = new DamageInfo.HitImpulse(Vector3.Left, 3)
            };
            hit.Tags.Add("Fire");
            Damageable passive = forwarder;
            passive.Health = 20;
            Check(passive.Health == 0 && passive.MaxArmour == 0, "Default health and armour accessors");
            Damageable pool = health;
            pool.Armour = 4;
            Check(hitbox.TakeDamage(hit), "Nearest owner did not receive the hit");
            Check(health.Health == 94 && health.Armour == 0 && forwarder.Calls == 1, "Accepted damage and mitigation");
            Check(retired.Calls == 0 && hidden.Calls == 0 && other.Calls == 0, "Disabled, retired or sibling receiver ran");
            events.RemoveOnHit = null;
            Check(health.Last is Hit { Sequence: 42 } && health.Last.Attacker == sibling && health.Last.Damage == 10 &&
                  health.Last.Tags.Has("fire") && health.Last.ImpulseOnDeath?.Bone == 3, "Hit payload did not survive routing");
            Check(hit.Damage == 20 && hit.Attacker == this && string.Join(",", events.Order) == "before,after", "Input mutation or event order");
            events.CancelHit = true;
            Check(!victim.TakeDamage(hit) && health.Calls == 1, "Cancelled damage reached receivers");
            events.CancelHit = false;
            health.HandleTrace = true;
            Check(hitbox.TraceAttack(hit) && health.Calls == 1, "Handled trace dealt damage twice");
            health.HandleTrace = false;
            Check(hitbox.TraceAttack(hit) && health.Health == 74 && hit.Damage == 20, "Trace adjustment or input isolation");
            events.Order.Clear();
            events.CancelDeath = true;
            var lethal = new DamageInfo(500, this, null, hitbox);
            Check(victim.TakeDamage(lethal) && pool.Health == 1 && events.Death == null &&
                  string.Join(",", events.Order) == "before,after,dying", "Cancelled death did not restore health");
            events.CancelDeath = false;
            events.Order.Clear();
            Check(victim.TakeDamage(lethal, _ => sibling) && events.Death.Victim == victim &&
                  events.Death.Instigator == sibling && events.Death.Ragdoll == sibling &&
                  string.Join(",", events.Order) == "before,after,dying,died", "Settled death data or event order");
            pool.Health = 100;
            events.SuppressRagdoll = true;
            Check(health.TakeDamage(lethal, _ => throw new Exception("Ragdoll creation was suppressed")) &&
                  events.Death.Ragdoll == null, "Component dispatch or ragdoll suppression");
            victim.QueueFree();
            Check(!victim.TakeDamage(hit), "A queued victim accepted a hit");
            GD.Print("IRON_GAMEPLAY_DAMAGE_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}

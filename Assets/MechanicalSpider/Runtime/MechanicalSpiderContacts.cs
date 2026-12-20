using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

[DisallowMultipleComponent]
public sealed class MechanicalSpiderContacts : MonoBehaviour
{
    [SerializeField] private Rigidbody[] contactBodies;
    [SerializeField, Min(.1f)] private float spiderMass = 20f;

    private struct Contact
    {
        public Rigidbody body;
        public Transform part;
        public Collider shape;
        public Vector3 offset, extension;
        public float capsuleHeight;
        public Quaternion rotation;
    }

    private Contact[] contacts;
    private Transform contactsRoot;
    private CharacterController controller;
    private readonly Collider[] nearbyShapes = new Collider[96];
    private readonly HashSet<Collider> heavyNearby = new();
    private readonly Dictionary<Collider, List<Collider>> heavyIgnores = new();
    private readonly List<Collider> expiredIgnores = new();

    private void Awake()
    {
        if (contactBodies == null || contactBodies.Length == 0)
            return;

        controller = GetComponent<CharacterController>();
        var rig = new GameObject(gameObject.name + " Physics Contacts");
        SceneManager.MoveGameObjectToScene(rig, gameObject.scene);
        contactsRoot = rig.transform;
        contacts = new Contact[contactBodies.Length];

        for (int i = 0; i < contactBodies.Length; i++)
        {
            Rigidbody body = contactBodies[i];
            if (body == null)
                continue;

            Transform proxy = body.transform;
            contacts[i] = new Contact
            {
                body = body,
                part = proxy.parent,
                shape = body.GetComponent<Collider>(),
                capsuleHeight = body.TryGetComponent(out CapsuleCollider capsule) ? capsule.height : 0f,
                offset = proxy.localPosition,
                rotation = proxy.localRotation
            };

            // The animated parts move in Update. Their detached proxies move
            // through the solver in FixedUpdate and impart contact velocity.
            proxy.SetParent(contactsRoot, true);
        }
    }

    private void OnEnable()
    {
        if (contactsRoot == null)
            return;

        contactsRoot.gameObject.SetActive(true);
        foreach (Contact contact in contacts)
        {
            if (contact.body == null || contact.part == null)
                continue;

            contact.body.position = contact.part.TransformPoint(contact.offset + contact.extension * .5f);
            contact.body.rotation = contact.part.rotation * contact.rotation;
            if (controller != null && contact.shape != null)
                Physics.IgnoreCollision(controller, contact.shape);
        }
        UpdateHeavyContacts();
    }

    private void FixedUpdate()
    {
        if (contacts == null)
            return;

        UpdateHeavyContacts();
        foreach (Contact contact in contacts)
        {
            if (contact.body == null)
                continue;

            if (contact.part == null)
            {
                if (contact.shape != null)
                    contact.shape.enabled = false;
                continue;
            }

            Vector3 position = contact.part.TransformPoint(contact.offset + contact.extension * .5f);
            Quaternion rotation = contact.part.rotation * contact.rotation;
            contact.body.MovePosition(position);
            contact.body.MoveRotation(rotation);
        }
    }

    internal bool IsHeavy(Rigidbody body) => body != null && body.mass > spiderMass;

    private void UpdateHeavyContacts()
    {
        // Cover both ends of the next kinematic move before the physics step.
        Bounds nearby = new Bounds(transform.position, Vector3.one);
        foreach (Contact contact in contacts)
            if (contact.body != null && contact.part != null)
            {
                nearby.Encapsulate(contact.body.position);
                nearby.Encapsulate(contact.part.TransformPoint(contact.offset + contact.extension * .5f));
            }
        nearby.Expand(1.8f);
        int count = Physics.OverlapBoxNonAlloc(nearby.center, nearby.extents, nearbyShapes, Quaternion.identity,
            Physics.AllLayers, QueryTriggerInteraction.Ignore);

        heavyNearby.Clear();
        for (int i = 0; i < count; i++)
        {
            Collider shape = nearbyShapes[i];
            Rigidbody body = shape.attachedRigidbody;
            if (body == null || body.isKinematic || !IsHeavy(body))
                continue;

            heavyNearby.Add(shape);
            if (!heavyIgnores.TryGetValue(shape, out List<Collider> ownedPairs))
            {
                ownedPairs = new List<Collider>(contacts.Length);
                heavyIgnores.Add(shape, ownedPairs);
            }

            foreach (Contact contact in contacts)
            {
                Collider proxy = contact.shape;
                if (proxy == null || !proxy.enabled || Physics.GetIgnoreCollision(proxy, shape))
                    continue;

                Physics.IgnoreCollision(proxy, shape, true);
                if (!ownedPairs.Contains(proxy))
                    ownedPairs.Add(proxy);
            }
        }

        expiredIgnores.Clear();
        foreach (var pair in heavyIgnores)
            if (pair.Key == null || (pair.Key.enabled && pair.Key.gameObject.activeInHierarchy && !heavyNearby.Contains(pair.Key)))
            {
                RestoreHeavyContact(pair.Key, pair.Value);
                expiredIgnores.Add(pair.Key);
            }

        foreach (Collider shape in expiredIgnores)
            heavyIgnores.Remove(shape);
    }

    private static void RestoreHeavyContact(Collider shape, List<Collider> ownedPairs)
    {
        if (shape == null || !shape.gameObject.activeInHierarchy)
            return;

        foreach (Collider proxy in ownedPairs)
            if (proxy != null && proxy.gameObject.activeInHierarchy)
                Physics.IgnoreCollision(proxy, shape, false);
    }

    internal bool TryGetPoseProxy(Transform part, out Collider shape, out Vector3 offset, out Quaternion rotation)
    {
        if (contacts != null)
            foreach (Contact contact in contacts)
                if (contact.part == part && contact.shape != null)
                {
                    shape = contact.shape;
                    offset = contact.offset + contact.extension * .5f;
                    rotation = contact.rotation;
                    return true;
                }

        shape = null;
        offset = Vector3.zero;
        rotation = Quaternion.identity;
        return false;
    }

    internal void SetLinkExtension(Transform link, Vector3 value)
    {
        if (contacts == null)
            return;

        for (int i = 0; i < contacts.Length; i++)
        {
            ref Contact contact = ref contacts[i];
            if (contact.part != link || contact.shape is not CapsuleCollider capsule)
                continue;

            if (contact.extension != value)
            {
                contact.extension = value;
                capsule.height = contact.capsuleHeight + value.magnitude;
            }
            return;
        }
    }

    internal void GetContactShapes(List<Collider> shapes)
    {
        shapes.Clear();
        if (controller != null)
            shapes.Add(controller);
        if (contacts != null)
            foreach (Contact contact in contacts)
                if (contact.shape != null)
                    shapes.Add(contact.shape);
    }

    public bool Owns(Collider shape)
        => contactsRoot != null && shape.transform.IsChildOf(contactsRoot);

    private void OnDisable()
    {
        foreach (var pair in heavyIgnores)
            RestoreHeavyContact(pair.Key, pair.Value);
        heavyIgnores.Clear();

        if (contactsRoot != null)
            contactsRoot.gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (contactsRoot != null)
            Destroy(contactsRoot.gameObject);
    }
}

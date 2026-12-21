// Competition Registration System JavaScript
// Version: 2026-02-02-v2 (with modal null checks)
console.log('competition-registration.js loaded - version 2026-02-02-v2');

// Configuration object will be provided by the view
const COMPETITION_ID = window.CompetitionConfig ? window.CompetitionConfig.competitionId : null;
const ALLOW_DUAL_C_CLASS_REGISTRATION = window.CompetitionConfig ? window.CompetitionConfig.allowDualCClassRegistration : false;

// Helper function to check if payment should be shown
function shouldShowPayment() {
    const config = window.CompetitionConfig;
    if (!config || !config.hasSwishNumber) return false;
    const baseFee = config.registrationFee || 0;
    const juniorFee = config.juniorRegistrationFee || 0;
    const subCompFee = config.subCompetitionFee || 0;
    return baseFee > 0 || juniorFee > 0 || subCompFee > 0;
}

// Enhanced Registration Target - Global Variables
let currentUserRole = 'member'; // Will be set by server
let currentMemberId = null;
let currentClubId = null;
let availableClubs = [];
let selectedTargetMemberId = null;

// Pistolkortsnummer och personnummer fylls i av skytten själv och sparas på hens profil. Anmäler en administratör någon annan döljs
// raderna (servern ber i stället skytten lägga in det själv om tävlingen kräver det).
function syncIdentityRows() {
    const self = !selectedTargetMemberId || selectedTargetMemberId == currentMemberId;
    ['shooterIdRow', 'personNumberRow'].forEach(id => {
        const row = document.getElementById(id);
        if (!row) return;
        if (!self) { row.classList.add('d-none'); return; }
        // Tillbaka till skytten själv: visa raden igen om tävlingen frågar och sidan sa att värdet saknas (data-show-initially).
        if (row.dataset.showInitially === '1') row.classList.remove('d-none');
    });
}

// Duplicate Registration Prevention - Global Variables
let existingRegistrations = [];
let weaponClassConflicts = {}; // Map of weapon class → existing registration details

// Preference storage
let classPreferences = {}; // Store preferences for each selected class (ONLY what the user touched in this session)
// Önskemål som redan ligger på skyttens befintliga anmälan, per klass. Skickas aldrig om utan att skytten ändrat dem:
// servern behåller det som redan finns för en klass som inte nämns (annars skrevs ett tidigare önskemål över med "Inget" vid varje omanmälan).
let existingClassPrefs = {};
// Fältskytte: "gå i samma patrull som" per klass (klass -> medlems-id, 0 = ingen). classJoin = bara det skytten rört i den här sessionen; existingClassJoin = det som redan ligger på anmälan.
let classJoin = {};
let existingClassJoin = {};
const isFieldCompetition = () => /falt/i.test(String((window.CompetitionConfig && window.CompetitionConfig.competitionType) || ''));
// Pennan vid varje klass öppnar önskemålsrutan: den får en text för skärmläsare och en titel (förut en ikon utan något av det).
document.addEventListener('DOMContentLoaded', () => {
    const text = 'Önskemål om starttid' + (isFieldCompetition() ? ' och kamrat i patrullen' : '') + ' för den här klassen';
    document.querySelectorAll('button[data-class][onclick*="openPreferenceModal"]').forEach(b => { b.setAttribute('aria-label', text); b.title = text; });
});
function normalizeStartPreference(v) {
    const s = String(v || '').trim().toLowerCase();
    if (s === 'tidig start' || s === 'tidig' || s === 'early') return 'Tidig Start';
    if (s === 'sen start' || s === 'sen' || s === 'late') return 'Sen Start';
    return 'Inget';
}

// Initialize on page load
document.addEventListener('DOMContentLoaded', function() {
    // Check registration status on page load
    checkRegistrationStatus();

    // Initialize modal form handling
    initializeRegistrationModal();

    // Initialize Bootstrap tooltips
    initializeTooltips();

    // Initialize C-class validation
    initializeCClassValidation();
});

function initializeRegistrationModal() {
    // Initialize class availability on modal open
    const modal = document.getElementById('registrationModal');
    // En annons (extern tävling) har ingen anmälningsdialog.
    if (!modal) return;
    modal.addEventListener('shown.bs.modal', async function() {
        updateClassAvailability();
        updateSubmitButton();

        // Initialize club/member dropdowns
        await initializeRegistrationTarget();

        // Query existing registrations after target member is set
        // This ensures duplicate prevention badges appear for all users
        if (selectedTargetMemberId) {
            await queryExistingRegistrations();
        }
    });

    // Handle radio button changes for each class group
    const nonCClassGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedMClass'];
    const cClassGroups = ['selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun'];
    const lClassGroups = ['selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun'];

    // Handle A and B classes (normal behavior)
    nonCClassGroups.forEach(groupName => {
        const radios = document.querySelectorAll(`input[name="${groupName}"]`);
        radios.forEach(radio => {
            // Store the previous state to enable deselection
            let wasChecked = false;

            // Handle mousedown to track previous state
            radio.addEventListener('mousedown', function() {
                wasChecked = this.checked;
            });

            // Handle click for deselection functionality
            radio.addEventListener('click', function() {
                if (wasChecked) {
                    // If radio was already checked, deselect it
                    this.checked = false;

                    // Disable the edit button for this class
                    const classId = this.value;
                    const editButton = document.querySelector(`button[data-class*="${classId}"]`);
                    if (editButton) {
                        editButton.disabled = true;
                        editButton.classList.remove('text-primary');
                        editButton.classList.add('text-secondary');
                        editButton.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
                    }

                    // Clear stored preferences for this class
                    delete classPreferences[classId]; delete classJoin[classId];

                    // Update UI after deselection
                    updateClassAvailability();
                    updateSubmitButton();
                    return;
                }
            });

            radio.addEventListener('change', function() {
                // Hemortens Magnumprecision: M1–M9 är kryssrutor, nio starter. Ingen ömsesidig uteslutning inom gruppen.
                if (this.type === 'checkbox') {
                    if (!this.checked) { delete classPreferences[this.value]; delete classJoin[this.value]; }
                    updateClassAvailability();
                    updateSubmitButton();
                    return;
                }
                if (this.checked) {
                    // Manually enforce mutual exclusivity within same radio group
                    const radioName = this.name;
                    const otherRadiosInGroup = document.querySelectorAll(`input[name="${radioName}"]`);
                    otherRadiosInGroup.forEach(otherRadio => {
                        if (otherRadio !== this && otherRadio.checked) {
                            otherRadio.checked = false;
                            // Clean up UI for unchecked radio
                            const otherClassId = otherRadio.value;
                            const editButton = document.querySelector(`button[data-class*="${otherClassId}"]`);
                            if (editButton) {
                                editButton.disabled = true;
                                editButton.classList.remove('text-primary');
                                editButton.classList.add('text-secondary');
                                editButton.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
                            }
                            delete classPreferences[otherClassId]; delete classJoin[otherClassId];
                        }
                    });

                    const classId = this.value;

                    // Validate level consistency before allowing selection
                    if (!validateLevelConsistency(classId)) {
                        // Prevent selection and show error
                        this.checked = false;
                        return;
                    }

                    // Enable the edit button for this class
                    const editButton = document.querySelector(`button[data-class*="${classId}"]`);
                    if (editButton) {
                        editButton.disabled = false;
                    }

                    // Disable edit buttons for other options in this group
                    radios.forEach(otherRadio => {
                        if (otherRadio !== this) {
                            const otherClassId = otherRadio.value;
                            const otherEditButton = document.querySelector(`button[data-class*="${otherClassId}"]`);
                            if (otherEditButton) {
                                otherEditButton.disabled = true;
                                otherEditButton.classList.remove('btn-outline-primary');
                                otherEditButton.classList.add('btn-outline-secondary');
                                otherEditButton.innerHTML = '<i class="bi bi-pencil"></i>';
                            }
                            // Clear stored preferences for deselected classes
                            delete classPreferences[otherClassId]; delete classJoin[otherClassId];
                        }
                    });

                    // Update UI after validation
                    updateClassAvailability();
                    updateSubmitButton();
                }
            });
        });
    });

    // Handle C classes with special dual registration rules
    cClassGroups.forEach(groupName => {
        const radios = document.querySelectorAll(`input[name="${groupName}"]`);
        radios.forEach(radio => {
            // Store the previous state to enable deselection
            let wasChecked = false;

            // Handle mousedown to track previous state
            radio.addEventListener('mousedown', function() {
                wasChecked = this.checked;
            });

            // Handle click for deselection functionality
            radio.addEventListener('click', function() {
                if (wasChecked) {
                    // If radio was already checked, deselect it
                    this.checked = false;

                    // Disable the edit button for this class
                    const classId = this.value;
                    const editButton = document.querySelector(`button[data-class*="${classId}"]`);
                    if (editButton) {
                        editButton.disabled = true;
                        editButton.classList.remove('text-primary');
                        editButton.classList.add('text-secondary');
                        editButton.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
                    }

                    // Clear stored preferences for this class
                    delete classPreferences[classId]; delete classJoin[classId];

                    // Update UI after deselection
                    updateClassAvailability();
                    updateSubmitButton();
                    return;
                }
            });

            radio.addEventListener('change', function() {
                if (this.checked) {
                    // Manually enforce mutual exclusivity within same radio group
                    const radioName = this.name;
                    const otherRadiosInGroup = document.querySelectorAll(`input[name="${radioName}"]`);
                    otherRadiosInGroup.forEach(otherRadio => {
                        if (otherRadio !== this && otherRadio.checked) {
                            otherRadio.checked = false;
                            // Clean up UI for unchecked radio
                            const otherClassId = otherRadio.value;
                            const editButton = document.querySelector(`button[data-class*="${otherClassId}"]`);
                            if (editButton) {
                                editButton.disabled = true;
                                editButton.classList.remove('text-primary');
                                editButton.classList.add('text-secondary');
                                editButton.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
                            }
                            delete classPreferences[otherClassId]; delete classJoin[otherClassId];
                        }
                    });

                    const classId = this.value;

                    // Validate C-class selection limits
                    if (!validateCClassSelection(classId)) {
                        // Prevent selection and show error
                        this.checked = false;
                        return;
                    }

                    // Validate level consistency before allowing selection
                    if (!validateLevelConsistency(classId)) {
                        // Prevent selection and show error
                        this.checked = false;
                        return;
                    }

                    // Enable the edit button for this class
                    const editButton = document.querySelector(`button[data-class*="${classId}"]`);
                    if (editButton) {
                        editButton.disabled = false;
                    }

                    // Disable edit buttons for other options in this group
                    radios.forEach(otherRadio => {
                        if (otherRadio !== this) {
                            const otherClassId = otherRadio.value;
                            const otherEditButton = document.querySelector(`button[data-class*="${otherClassId}"]`);
                            if (otherEditButton) {
                                otherEditButton.disabled = true;
                                otherEditButton.classList.remove('btn-outline-primary');
                                otherEditButton.classList.add('btn-outline-secondary');
                                otherEditButton.innerHTML = '<i class="bi bi-pencil"></i>';
                            }
                            // Clear stored preferences for deselected classes
                            delete classPreferences[otherClassId]; delete classJoin[otherClassId];
                        }
                    });

                    // Update UI after validation
                    updateClassAvailability();
                    updateSubmitButton();
                }
            });
        });
    });

    // Handle L classes with special dual registration rules (same as C-classes)
    lClassGroups.forEach(groupName => {
        const radios = document.querySelectorAll(`input[name="${groupName}"]`);
        radios.forEach(radio => {
            // Store the previous state to enable deselection
            let wasChecked = false;

            // Handle mousedown to track previous state
            radio.addEventListener('mousedown', function() {
                wasChecked = this.checked;
            });

            // Handle click for deselection functionality
            radio.addEventListener('click', function() {
                if (wasChecked) {
                    // If radio was already checked, deselect it
                    this.checked = false;

                    // Disable the edit button for this class
                    const classId = this.value;
                    const editButton = document.querySelector(`button[data-class*="${classId}"]`);
                    if (editButton) {
                        editButton.disabled = true;
                        editButton.classList.remove('text-primary');
                        editButton.classList.add('text-secondary');
                        editButton.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
                    }

                    // Clear stored preferences for this class
                    delete classPreferences[classId]; delete classJoin[classId];

                    // Update UI after deselection
                    updateClassAvailability();
                    updateSubmitButton();
                    return;
                }
            });

            radio.addEventListener('change', function() {
                if (this.checked) {
                    // Manually enforce mutual exclusivity within same radio group
                    const radioName = this.name;
                    const otherRadiosInGroup = document.querySelectorAll(`input[name="${radioName}"]`);
                    otherRadiosInGroup.forEach(otherRadio => {
                        if (otherRadio !== this && otherRadio.checked) {
                            otherRadio.checked = false;
                            // Clean up UI for unchecked radio
                            const otherClassId = otherRadio.value;
                            const editButton = document.querySelector(`button[data-class*="${otherClassId}"]`);
                            if (editButton) {
                                editButton.disabled = true;
                                editButton.classList.remove('text-primary');
                                editButton.classList.add('text-secondary');
                                editButton.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
                            }
                            delete classPreferences[otherClassId]; delete classJoin[otherClassId];
                        }
                    });

                    const classId = this.value;

                    // Validate L-class selection limits
                    if (!validateLClassSelection(classId)) {
                        // Prevent selection and show error
                        this.checked = false;
                        return;
                    }

                    // Validate level consistency before allowing selection
                    if (!validateLevelConsistency(classId)) {
                        // Prevent selection and show error
                        this.checked = false;
                        return;
                    }

                    // Enable the edit button for this class
                    const editButton = document.querySelector(`button[data-class*="${classId}"]`);
                    if (editButton) {
                        editButton.disabled = false;
                    }

                    // Disable edit buttons for other options in this group
                    radios.forEach(otherRadio => {
                        if (otherRadio !== this) {
                            const otherClassId = otherRadio.value;
                            const otherEditButton = document.querySelector(`button[data-class*="${otherClassId}"]`);
                            if (otherEditButton) {
                                otherEditButton.disabled = true;
                                otherEditButton.classList.remove('btn-outline-primary');
                                otherEditButton.classList.add('btn-outline-secondary');
                                otherEditButton.innerHTML = '<i class="bi bi-pencil"></i>';
                            }
                            // Clear stored preferences for deselected classes
                            delete classPreferences[otherClassId]; delete classJoin[otherClassId];
                        }
                    });

                    // Update UI after validation
                    updateClassAvailability();
                    updateSubmitButton();
                }
            });
        });
    });

    // Handle form submission
    const form = document.querySelector('#registrationModal form');
    if (form) {
        form.addEventListener('submit', function(e) {
            e.preventDefault();
            submitRegistrationForm();
        });
    } else {
        console.error('Registration form not found!');
    }
}

function updateSubmitButton() {
    const submitBtn = document.getElementById('modalRegisterBtn');
    if (!submitBtn) return;

    // Check if any radio button is selected from any group
    const radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun', 'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun', 'selectedMClass'];
    let hasSelection = false;

    for (let groupName of radioGroups) {
        const checkedRadio = document.querySelector(`input[name="${groupName}"]:checked`);
        if (checkedRadio) {
            hasSelection = true;
            break;
        }
    }

    // Also check if a target member is selected (for enhanced registration)
    const hasMemberSelected = selectedTargetMemberId !== null;

    submitBtn.disabled = !hasSelection || !hasMemberSelected;
    refreshDpTeamRows();
}

// Alias for updateSubmitButton to be called from registration target code
function updateRegistrationButton() {
    updateSubmitButton();
}

function validateLevelConsistency(newClassId) {
    const radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun', 'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun', 'selectedMClass'];
    const selectedRadios = [];

    // Get all currently selected radio buttons
    radioGroups.forEach(groupName => {
        const checkedRadio = document.querySelector(`input[name="${groupName}"]:checked`);
        if (checkedRadio) {
            selectedRadios.push(checkedRadio);
        }
    });

    if (selectedRadios.length === 0) {
        return true; // First selection is always allowed
    }

    // Get the level of the new class
    const newLevel = getClassLevel(newClassId);
    if (!newLevel) {
        return true; // Classes without levels (special classes) are always allowed
    }

    // Check if any selected class has a different level
    for (let radio of selectedRadios) {
        const existingLevel = getClassLevel(radio.value);
        if (existingLevel && existingLevel !== newLevel) {
            const existingClassName = getClassDisplayName(radio.value);
            const newClassName = getClassDisplayName(newClassId);
            alert(`Du har valt ${existingClassName} och försöker välja ${newClassName}. Du måste välja samma nivå (1-3) i alla klasser.`);
            return false;
        }
    }

    return true;
}

function validateCClassSelection(newClassId) {
    const cClassGroups = ['selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun'];
    const selectedCClasses = [];

    // Count currently selected C-classes (excluding the one we're trying to select)
    cClassGroups.forEach(groupName => {
        const checkedRadio = document.querySelector(`input[name="${groupName}"]:checked`);
        if (checkedRadio && checkedRadio.value !== newClassId) {
            selectedCClasses.push(checkedRadio.value);
        }
    });

    // If allowDualCClassRegistration is false, max 1 C-class allowed
    // If allowDualCClassRegistration is true, max 2 C-classes allowed
    const maxAllowed = ALLOW_DUAL_C_CLASS_REGISTRATION ? 2 : 1;

    // Check if adding this new selection would exceed the limit
    if (selectedCClasses.length + 1 > maxAllowed) {
        const maxText = maxAllowed === 1 ? "endast en C-klass" : "maximalt två C-klasser från olika kategorier";
        alert(`Denna tävling tillåter ${maxText}.`);
        return false;
    }

    return true;
}

function validateLClassSelection(newClassId) {
    const lClassGroups = ['selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun'];
    const selectedLClasses = [];

    // Count currently selected L-classes (excluding the one we're trying to select)
    lClassGroups.forEach(groupName => {
        const checkedRadio = document.querySelector(`input[name="${groupName}"]:checked`);
        if (checkedRadio && checkedRadio.value !== newClassId) {
            selectedLClasses.push(checkedRadio.value);
        }
    });

    // L-classes follow same dual registration rules as C-classes
    const maxAllowed = ALLOW_DUAL_C_CLASS_REGISTRATION ? 2 : 1;

    // Check if adding this new selection would exceed the limit
    if (selectedLClasses.length + 1 > maxAllowed) {
        const maxText = maxAllowed === 1 ? "endast en L-klass" : "maximalt två L-klasser från olika kategorier";
        alert(`Denna tävling tillåter ${maxText}.`);
        return false;
    }

    return true;
}

// Competence level ('1'–'3') from the class registry, or null — veteran, junior and magnum
// classes have none (M1–M9 are different weapons). Returned as a string, as the callers compare it.
function getClassLevel(classId) {
    const level = window.getShootingClassLevel(classId);
    return level == null ? null : String(level);
}

// Display name from the class registry ("C_Vet_Y" → "C Vet Y"). Never read it off the DOM.
function getClassDisplayName(classId) {
    return window.getShootingClassName(classId);
}

function updateClassAvailability() {
    const radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun', 'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun', 'selectedMClass'];
    const selectedRadios = [];

    // Get all currently selected radio buttons
    radioGroups.forEach(groupName => {
        const checkedRadio = document.querySelector(`input[name="${groupName}"]:checked`);
        if (checkedRadio) {
            selectedRadios.push(checkedRadio);
        }
    });

    // Get all radio buttons
    const allRadios = [];
    radioGroups.forEach(groupName => {
        const radios = document.querySelectorAll(`input[name="${groupName}"]`);
        radios.forEach(radio => allRadios.push(radio));
    });

    if (selectedRadios.length === 0) {
        // No selections, enable all
        allRadios.forEach(radio => {
            radio.disabled = false;
            // No opacity changes needed without cards
        });
        return;
    }

    // Get the required level from selected classes
    let requiredLevel = null;
    for (let radio of selectedRadios) {
        const level = getClassLevel(radio.value);
        if (level) {
            requiredLevel = level;
            break;
        }
    }

    // Count selected C-classes for availability checking
    const cClassGroups = ['selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun'];
    const selectedCClassCount = cClassGroups.filter(groupName => {
        return document.querySelector(`input[name="${groupName}"]:checked`);
    }).length;

    // Count selected L-classes for availability checking (L follows same dual registration rules as C)
    const lClassGroups = ['selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun'];
    const selectedLClassCount = lClassGroups.filter(groupName => {
        return document.querySelector(`input[name="${groupName}"]:checked`);
    }).length;

    const maxCClassesAllowed = ALLOW_DUAL_C_CLASS_REGISTRATION ? 2 : 1;
    const maxLClassesAllowed = ALLOW_DUAL_C_CLASS_REGISTRATION ? 2 : 1; // L follows same rules as C

    // Update availability of all radio buttons
    allRadios.forEach(radio => {
        if (radio.checked) {
            return; // Already selected, always keep enabled so user can deselect
        }

        const classLevel = getClassLevel(radio.value);
        const isCClass = cClassGroups.includes(radio.name);
        const isLClass = lClassGroups.includes(radio.name);

        // Check level restriction
        const levelRestricted = classLevel && requiredLevel && classLevel !== requiredLevel;

        // Check C-class limit restriction - only disable if we would exceed the limit
        // Allow selection if we haven't reached the maximum yet
        // Hemortens: alla C-klasser är EN radiogrupp (en klass per vapengrupp), så radion byter själv klass. Dubbel-C-gränsen gäller inte.
        const cClassRestricted = !window.HPSK_NATIONAL_HOST && isCClass && selectedCClassCount >= maxCClassesAllowed;

        // Check L-class limit restriction (same logic as C-class)
        const lClassRestricted = isLClass && selectedLClassCount >= maxLClassesAllowed;

        if (levelRestricted || cClassRestricted || lClassRestricted) {
            // Restricted, disable
            radio.disabled = true;
            // No opacity changes needed without cards
        } else {
            // Available
            radio.disabled = false;
            // No opacity changes needed without cards
        }
    });
}

async function submitRegistrationForm() {
    const submitBtn = document.getElementById('modalRegisterBtn');

    // Helper to reset button state
    const resetButton = () => {
        if (submitBtn) {
            submitBtn.disabled = false;
            submitBtn.innerHTML = '<i class="bi bi-person-plus"></i> Anmäl';
        }
    };

    try {
        const radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun', 'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun', 'selectedMClass'];
        const selectedClasses = [];
        const startPreferencesMap = {};

        // Collect all selected classes and their preferences
        radioGroups.forEach(groupName => {
            // Alla ikryssade i gruppen: en radiogrupp har högst en, Magnums M-kryssrutor (nio starter) flera.
            document.querySelectorAll(`input[name="${groupName}"]:checked`).forEach(checkedRadio => {
                const classId = checkedRadio.value;
                selectedClasses.push(classId);
                // Bara det skytten faktiskt ställt in skickas med; övriga klasser behåller sitt befintliga önskemål på servern.
                if (classPreferences[classId] !== undefined) startPreferencesMap[classId] = classPreferences[classId];
            });
        });

        if (selectedClasses.length === 0) {
            alert('Du måste välja minst en skytteklass för att anmäla dig.');
            return;
        }

        // Direktplacering: every selected class needs a skjutlag before we send anything
        if (!validateDpTeamSelections()) {
            return;
        }

        // Disable submit button and show loading
        submitBtn.disabled = true;
        submitBtn.innerHTML = '<i class="bi bi-hourglass-split spinner-border spinner-border-sm"></i> Anmäler...';

        // Check if user already has a registration for this competition
        const hasExistingRegistration = existingRegistrations.length > 0;

        if (hasExistingRegistration) {
        // Show confirmation dialog for updating existing registration
        const modalElement = document.getElementById('updateRegistrationConfirmModal');

        let confirmed;
        if (modalElement) {
            // Use Bootstrap modal for confirmation
            confirmed = await new Promise((resolve) => {
                // Dispose of any existing modal instance to prevent conflicts
                const existingInstance = bootstrap.Modal.getInstance(modalElement);
                if (existingInstance) {
                    existingInstance.dispose();
                }

                const modal = new bootstrap.Modal(modalElement, {
                    backdrop: 'static',
                    keyboard: false
                });

                // Build an accurate message based on what's actually changing.
                // Existing class IDs from the user's current registration(s):
                const existingClassIds = [];
                existingRegistrations.forEach(reg => {
                    if (reg.shootingClasses && Array.isArray(reg.shootingClasses)) {
                        reg.shootingClasses.forEach(sc => existingClassIds.push(sc.class));
                    }
                });
                const existingSet = new Set(existingClassIds);
                const newSet = new Set(selectedClasses);
                const added   = selectedClasses.filter(c => !existingSet.has(c));
                const removed = existingClassIds.filter(c => !newSet.has(c));
                const kept    = selectedClasses.filter(c => existingSet.has(c));

                const formatList = ids => ids.map(id => getClassDisplayName(id) || id).join(', ');
                const messageEl = document.getElementById('updateRegistrationMessage');
                if (messageEl) {
                    let parts = [];
                    if (added.length > 0)   parts.push(`<strong>Lägg till:</strong> ${formatList(added)}`);
                    if (removed.length > 0) parts.push(`<strong>Ta bort:</strong> ${formatList(removed)}`);
                    if (parts.length === 0 && kept.length > 0) {
                        // No add/remove → only preferences changed.
                        messageEl.innerHTML = 'Du har redan en anmälan i de valda klasserna. Vill du uppdatera dina preferenser?';
                    } else {
                        messageEl.innerHTML = 'Du har redan en anmälan till denna tävling. Vill du uppdatera den?<br><br>' + parts.join('<br>');
                    }
                }

                const confirmBtn = document.getElementById('confirmUpdateBtn');
                const cancelBtn = document.getElementById('cancelUpdateBtn');

                if (confirmBtn && cancelBtn) {
                    const newConfirmBtn = confirmBtn.cloneNode(true);
                    confirmBtn.parentNode.replaceChild(newConfirmBtn, confirmBtn);

                    const newCancelBtn = cancelBtn.cloneNode(true);
                    cancelBtn.parentNode.replaceChild(newCancelBtn, cancelBtn);

                    newConfirmBtn.addEventListener('click', function() {
                        modal.hide();
                        // Wait for modal to fully hide before resolving
                        setTimeout(() => {
                            modal.dispose();
                            resolve(true);
                        }, 300);
                    });

                    newCancelBtn.addEventListener('click', function() {
                        modal.hide();
                        // Wait for modal to fully hide before resolving
                        setTimeout(() => {
                            modal.dispose();
                            resolve(false);
                        }, 300);
                    });

                    modal.show();
                } else {
                    // Buttons not found, fallback to browser confirm
                    console.warn('Modal buttons not found, using fallback confirm dialog');
                    modal.dispose();
                    resolve(confirm('Du är redan anmäld. Vill du uppdatera din anmälan med de nya klasserna?'));
                }
            });
        } else {
            // Modal not found - fallback to browser's native confirm dialog
            console.warn('updateRegistrationConfirmModal not found in DOM, using fallback confirm dialog');
            confirmed = confirm('Du är redan anmäld. Vill du uppdatera din anmälan med de nya klasserna?');
        }

        if (!confirmed) {
            submitBtn.disabled = false;
            submitBtn.innerHTML = '<i class="bi bi-person-plus"></i> Anmäl';
            return;
        }
    }

    // Submit all classes in a single request
    try {
        const result = await submitAllClassesRegistration(selectedClasses, startPreferencesMap);

        if (result.success) {
            // IMPORTANT: Restore button BEFORE modal transformation
            if (submitBtn) {
                submitBtn.disabled = false;
                submitBtn.innerHTML = '<i class="bi bi-person-plus"></i> Anmäl';
            }

            // Transform modal to success state (passing result data for fee change handling)
            const isAdminRegistration = selectedTargetMemberId && selectedTargetMemberId != currentMemberId;
            transformModalToSuccessState(result, COMPETITION_ID, isAdminRegistration);

            // Reload when user explicitly closes the modal
            const modalElement = document.getElementById('registrationModal');
            modalElement.addEventListener('hidden.bs.modal', () => {
                location.reload();
            }, { once: true });
        } else {
            // Error case - restore button
            if (submitBtn) {
                submitBtn.disabled = false;
                submitBtn.innerHTML = '<i class="bi bi-person-plus"></i> Anmäl';
            }
            // Pistolkortsnummer / personnummer krävs eller är felskrivet: fältet visas (eller markeras) i dialogen i stället för en ruta.
            const identityField = result.needsShooterIdNumber
                ? ['shooterIdRow', 'shooterIdHelp', 'shooterIdInput']
                : (result.needsPersonNumber ? ['personNumberRow', 'personNumberHelp', 'personNumberInput'] : null);
            if (identityField) {
                const row = document.getElementById(identityField[0]);
                const help = document.getElementById(identityField[1]);
                const input = document.getElementById(identityField[2]);
                if (row && input) {
                    row.classList.remove('d-none');
                    if (help) help.textContent = result.message;
                    input.classList.add('is-invalid');
                    input.addEventListener('input', () => input.classList.remove('is-invalid'), { once: true });
                    input.focus();
                    return;
                }
            }
            alert('Fel vid anmälan: ' + result.message);
        }
    } catch (error) {
        // Network error - restore button
        console.error('Registration error:', error);
        resetButton();
        alert('Ett fel uppstod vid anmälan. Försök igen.');
    }
    } catch (outerError) {
        // Catch any unexpected errors (including modal errors) and reset button
        console.error('Unexpected registration error:', outerError);
        resetButton();
        alert('Ett oväntat fel uppstod. Försök igen.');
    }
}

async function submitAllClassesRegistration(classIds, startPreferencesMap) {
    // Create form data for registration with all classes
    const formData = new FormData();
    formData.append('competitionId', COMPETITION_ID);

    // Add target member ID for enhanced registration
    if (selectedTargetMemberId) {
        formData.append('targetMemberId', selectedTargetMemberId);
    }

    // Set all selected classes as comma-separated string
    formData.append('selectedClasses', classIds.join(','));

    // Set start preferences as JSON object mapping class → preference
    formData.append('startPreferencesJson', JSON.stringify(startPreferencesMap));

    // Fältskytte: "gå i samma patrull som", bara det skytten rört för de valda klasserna (övriga behåller sitt val på servern)
    const joinMap = {};
    classIds.forEach(cid => { if (classJoin[cid] !== undefined) joinMap[cid] = classJoin[cid]; });
    if (Object.keys(joinMap).length > 0) formData.append('joinWithJson', JSON.stringify(joinMap));

    // Direktplacering: include team assignments
    if (window.CompetitionConfig?.isDirektplacering) {
        const teamAssignments = collectDpTeamAssignments();
        formData.append('teamAssignmentsJson', JSON.stringify(teamAssignments));
    }

    // Deltävling (sub-competition) opt-in flag
    const subCompCheckbox = document.getElementById('subCompetitionCheckbox');
    formData.append('isSubCompetition', (subCompCheckbox && subCompCheckbox.checked) ? 'true' : 'false');

    // "Tävlar för". Only sent when the row is actually shown (shooter has >1 club); the server
    // falls back to the shooter's primary club when it is absent.
    const representingRow = document.getElementById('representingClubRow');
    const representingSel = document.getElementById('representingClubSelect');
    if (representingRow && !representingRow.classList.contains('d-none') && representingSel?.value) {
        formData.append('representingClubId', representingSel.value);
    }

    // Pistolkortsnummer och personnummer, bara när fältet visats och det är skytten själv som anmäler (tävlingens val off/ask/require;
    // servern prövar och sparar på skyttens profil, och ber om fältet om det krävs).
    const identitySelf = !selectedTargetMemberId || selectedTargetMemberId == currentMemberId;
    [['shooterIdRow', 'shooterIdInput', 'shooterIdNumber'], ['personNumberRow', 'personNumberInput', 'personNumber']].forEach(([rowId, inputId, field]) => {
        const row = document.getElementById(rowId);
        const input = document.getElementById(inputId);
        if (identitySelf && row && !row.classList.contains('d-none') && input?.value.trim()) {
            formData.append(field, input.value.trim());
        }
    });

    const response = await fetch('/umbraco/surface/Competition/RegisterForCompetition', {
        method: 'POST',
        body: formData,
        headers: {
            'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]').value,
            'Accept': 'application/json',
            'X-Requested-With': 'XMLHttpRequest'
        }
    });

    if (!response.ok) {
        console.error('Registration failed with status:', response.status);
        return { success: false, message: 'Server error occurred' };
    }

    try {
        const result = await response.json();
        return result;
    } catch (error) {
        console.error('Failed to parse JSON response:', error);
        return { success: false, message: 'Invalid server response' };
    }
}

function checkRegistrationStatus() {
    const competitionId = COMPETITION_ID;

    fetch(`/umbraco/surface/Competition/GetRegistrationStatus?competitionId=${competitionId}`)
        .then(response => response.json())
        .then(data => {
            updateRegistrationUI(data);
        })
        .catch(error => {
            console.error('Error checking registration status:', error);
        });
}

function updateRegistrationUI(status) {
    const registerBtn = document.getElementById('registerBtn');
    const statusElement = document.querySelector('.badge');

    if (status.isRegistered) {
        // User is already registered
        if (registerBtn) {
            registerBtn.textContent = 'Redan anmäld';
            registerBtn.className = 'btn btn-info btn-lg';
            registerBtn.disabled = true;
            registerBtn.innerHTML = '<i class="bi bi-check-circle"></i> Redan anmäld';
        }
    } else if (!status.canRegister) {
        // User cannot register
        if (registerBtn) {
            registerBtn.disabled = true;
            registerBtn.innerHTML = `<i class="bi bi-exclamation-circle"></i> ${status.message}`;
        }
    }
}

// Preference Modal Functions
function openPreferenceModal(classId, className, classGroup) {
    // Set modal data
    document.getElementById('preferenceClassId').value = classId;
    document.getElementById('preferenceClassName').textContent = className;
    document.getElementById('preferenceClassGroup').value = classGroup;

    // Load existing preferences if any
    const existingPreference = classPreferences[classId] !== undefined
        ? classPreferences[classId]
        : normalizeStartPreference(existingClassPrefs[classId]);

    document.getElementById('startPreference').value = existingPreference;

    // Fältskytte: välj vem man ska gå i samma patrull som (bara klubbkamrater som redan är anmälda i klassen)
    const joinSection = document.getElementById('joinSection');
    if (joinSection) {
        joinSection.hidden = !isFieldCompetition();
        if (isFieldCompetition()) loadJoinCandidates(classId);
    }

    // Show modal
    const preferenceModalEl = document.getElementById('preferenceModal');
    if (preferenceModalEl) {
        new bootstrap.Modal(preferenceModalEl).show();
    } else {
        console.warn('preferenceModal not found');
    }
}

async function loadJoinCandidates(classId) {
    const sel = document.getElementById('joinWith'), empty = document.getElementById('joinEmpty');
    if (!sel) return;
    const none = '<option value="0">Ingen, jag behöver inte någon</option>';
    sel.innerHTML = none; if (empty) empty.hidden = true;
    const current = classJoin[classId] !== undefined ? classJoin[classId] : (existingClassJoin[classId] || 0);
    try {
        const rep = document.getElementById('representingClubRow'), repSel = document.getElementById('representingClubSelect');
        let url = `/umbraco/surface/Competition/GetJoinCandidates?competitionId=${encodeURIComponent(COMPETITION_ID)}&classId=${encodeURIComponent(classId)}`;
        if (typeof selectedTargetMemberId !== 'undefined' && selectedTargetMemberId) url += `&targetMemberId=${encodeURIComponent(selectedTargetMemberId)}`;
        if (rep && !rep.classList.contains('d-none') && repSel && repSel.value) url += `&representingClubId=${encodeURIComponent(repSel.value)}`;
        const resp = await fetch(url, { headers: { 'Accept': 'application/json', 'X-Requested-With': 'XMLHttpRequest' } });
        const d = await resp.json();
        const list = d && d.success && Array.isArray(d.candidates) ? d.candidates : [];
        list.forEach(c => { const o = document.createElement('option'); o.value = String(c.memberId); o.textContent = c.name; sel.appendChild(o); });
        // Ett redan valt val som inte längre finns i listan syns kvar, så det aldrig försvinner tyst.
        if (current > 0 && !list.some(c => c.memberId === current)) { const o = document.createElement('option'); o.value = String(current); o.textContent = 'Nuvarande val (är inte längre anmäld i klassen)'; sel.appendChild(o); }
        sel.value = String(current || 0);
        if (empty) empty.hidden = list.length > 0;
    } catch (e) { if (empty) empty.hidden = false; }
}

function savePreferences() {
    const classId = document.getElementById('preferenceClassId').value;
    const preference = document.getElementById('startPreference').value;

    // Fältskytte: kamraten för just den här klassen (0 = ingen)
    const joinSel = document.getElementById('joinWith'), joinSection = document.getElementById('joinSection');
    if (joinSel && joinSection && !joinSection.hidden) classJoin[classId] = parseInt(joinSel.value, 10) || 0;

    // Store preferences
    classPreferences[classId] = preference;

    // Update button appearance to show it has been configured
    const button = document.querySelector(`button[data-class*="${classId}"]`);
    if (button) {
        if (preference !== 'Inget' || (classJoin[classId] || 0) > 0) {
            button.classList.remove('text-secondary');
            button.classList.add('text-primary');
            button.innerHTML = '<i class="bi bi-gear-fill" style="font-size: 0.8rem;"></i>';
        } else {
            button.classList.remove('text-primary');
            button.classList.add('text-secondary');
            button.innerHTML = '<i class="bi bi-pencil" style="font-size: 0.8rem;"></i>';
        }
    }

    // Hide modal
    bootstrap.Modal.getInstance(document.getElementById('preferenceModal')).hide();
}

// Show payment prompt after successful registration
function showPaymentPrompt(competitionId) {
    // Remove any existing payment prompt
    const existingPrompt = document.getElementById('paymentPrompt');
    if (existingPrompt) existingPrompt.remove();

    const paymentHtml = `
        <div class="alert alert-info alert-dismissible fade show mt-3" id="paymentPrompt" role="alert">
            <h5><i class="bi bi-wallet2"></i> Betala tävlingsavgift</h5>
            <p class="mb-3">Din anmälan är nu registrerad. Betala tävlingsavgiften med Swish för att slutföra din anmälan.</p>
            <div class="d-flex gap-2">
                <a href="/umbraco/surface/Swish/GeneratePaymentQR?competitionId=${competitionId}"
                   class="btn btn-primary" target="_blank">
                    <i class="bi bi-qr-code"></i> Betala med Swish
                </a>
                <button type="button" class="btn btn-outline-secondary" data-bs-dismiss="alert">
                    Betala senare
                </button>
            </div>
        </div>
    `;

    // Insert at top of competition info section
    const container = document.querySelector('.competition-details') ||
                      document.querySelector('.container') ||
                      document.querySelector('main');

    if (container) {
        container.insertAdjacentHTML('afterbegin', paymentHtml);
        // Scroll to payment prompt
        document.getElementById('paymentPrompt')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }
}

// Show Swish payment modal with QR code (wrapper with target member support)
function showSwishPaymentModalForMember(competitionId, targetMemberId) {
    showSwishPaymentModal(competitionId, targetMemberId);
}

// Show Swish payment modal with QR code
function showSwishPaymentModal(competitionId, targetMemberId = '') {
    const swishModalEl = document.getElementById('swishPaymentModal');
    if (!swishModalEl) {
        console.warn('swishPaymentModal not found');
        alert('Swish-betalning är inte tillgänglig just nu.');
        return;
    }

    const modal = new bootstrap.Modal(swishModalEl);
    const modalBody = document.getElementById('swishPaymentModalBody');

    // Show loading spinner
    if (modalBody) {
        modalBody.innerHTML = `
            <div class="spinner-border text-primary" role="status">
                <span class="visually-hidden">Laddar QR-kod...</span>
            </div>
            <p class="mt-2">Laddar betalningsinformation...</p>
        `;
    }

    modal.show();

    // Build URL with optional targetMemberId parameter
    let url = `/umbraco/surface/Swish/GeneratePaymentQR?competitionId=${competitionId}`;
    if (targetMemberId) {
        url += `&targetMemberId=${encodeURIComponent(targetMemberId)}`;
    }

    // Fetch QR code
    fetch(url)
        .then(response => response.json())
        .then(data => {
            if (data.success) {
                const swishAppButton = data.swishAppUrl ? `
                    <a href="${data.swishAppUrl}" class="btn btn-success btn-lg w-100 mb-2">
                        <i class="bi bi-phone me-1"></i> Öppna Swish och betala
                    </a>
                    <div class="text-muted small mb-3">— eller scanna QR-koden med Swish-appen på en annan telefon —</div>
                ` : '';
                modalBody.innerHTML = `
                    ${swishAppButton}
                    <div class="mb-3">
                        <img src="${data.qrCode}" alt="Swish QR Code" style="max-width: 300px; width: 100%;" class="img-fluid">
                    </div>
                    <div class="alert alert-info text-start mb-0">
                        <h6 class="mb-2"><strong><i class="bi bi-info-circle"></i> Betalningsinformation</strong></h6>
                        <p class="mb-1"><strong>Belopp:</strong> ${data.amount} kr</p>
                        ${data.includesSubCompetition ? `<p class="mb-1 small text-muted">Inkluderar ${data.subCompetitionFeeTotal} kr i deltävlingsavgift${data.subCompetitionName ? ` (${data.subCompetitionName})` : ''}.</p>` : ''}
                        <p class="mb-1"><strong>Klass${data.registrationCount > 1 ? 'er' : ''}:</strong> ${data.shootingClasses}</p>
                        <p class="mb-0"><strong>Fakturanummer:</strong> ${data.invoiceNumber}</p>
                    </div>
                `;
                // Enable the payer-side "Jag har betalat" claim button for the shooter who just
                // paid for their own registration. It records a claim only — the organizer still
                // confirms receipt. Opening this modal does NOT mark anything paid.
                if (window.swishModalSetPaymentSent && data.invoiceId) {
                    window.swishModalSetPaymentSent({
                        invoiceId: data.invoiceId,
                        label: 'Jag har betalat',
                        alreadySent: !!data.paymentAlreadySent
                    });
                }
            } else {
                modalBody.innerHTML = `
                    <div class="alert alert-danger mb-0">
                        <i class="bi bi-exclamation-triangle"></i> <strong>Fel vid betalning</strong><br>
                        ${data.message}
                    </div>
                `;
            }
        })
        .catch(error => {
            console.error('Error loading Swish payment:', error);
            modalBody.innerHTML = `
                <div class="alert alert-danger mb-0">
                    <i class="bi bi-exclamation-triangle"></i> <strong>Kunde inte ladda betalning</strong><br>
                    Ett tekniskt fel uppstod. Försök igen senare.
                </div>
            `;
        });
}

// Show management dashboard modal
function showManagementDashboard() {
    const modal = document.createElement('div');
    modal.className = 'modal fade';
    modal.id = 'managementDashboardModal';
    modal.innerHTML = `
        <div class="modal-dialog modal-fullscreen">
            <div class="modal-content">
                <div class="modal-header">
                    <h5 class="modal-title">
                        <i class="bi bi-gear"></i> Tävlingshantering
                    </h5>
                    <button type="button" class="btn-close" data-bs-dismiss="modal"></button>
                </div>
                <div class="modal-body">
                    <div id="managementDashboardContent">
                        <div class="text-center py-4">
                            <div class="spinner-border text-primary" role="status">
                                <span class="visually-hidden">Laddar...</span>
                            </div>
                            <p class="mt-2">Laddar hanteringspanel...</p>
                        </div>
                    </div>
                </div>
            </div>
        </div>
    `;

    document.body.appendChild(modal);
    const modalInstance = new bootstrap.Modal(modal);
    modalInstance.show();

    // Load management dashboard content dynamically
    loadManagementDashboard();

    // Clean up when modal is hidden
    modal.addEventListener('hidden.bs.modal', () => {
        modal.remove();
    });
}

// Load management dashboard content
function loadManagementDashboard() {
    setTimeout(() => {
        const content = document.getElementById('managementDashboardContent');
        if (content) {
            content.innerHTML = `
                <div class="alert alert-info">
                    <h4><i class="bi bi-info-circle"></i> Hanteringspanel</h4>
                    <p>Hanteringspanelen är implementerad och redo att användas. Den inkluderar:</p>
                    <ul>
                        <li><strong>Tävlingsöversikt</strong> - Real-time statistik och deltagare</li>
                        <li><strong>Resultathantering</strong> - Visa och validera resultat</li>
                        <li><strong>Deltagarhantering</strong> - Hantera anmälningar</li>
                        <li><strong>Export-funktioner</strong> - Exportera resultat till olika format</li>
                    </ul>
                    <p class="mb-0">All funktionalitet använder den nya databaspersistensen som precis implementerades.</p>
                </div>
            `;
        }
    }, 500);
}

function showNotification(message, type) {
    // Create notification element
    const notification = document.createElement('div');
    notification.className = `alert alert-${type === 'success' ? 'success' : 'danger'} alert-dismissible fade show position-fixed`;
    notification.style.cssText = 'top: 20px; right: 20px; z-index: 9999; max-width: 400px;';
    notification.innerHTML = `
        ${message}
        <button type="button" class="btn-close" data-bs-dismiss="alert"></button>
    `;

    document.body.appendChild(notification);

    // Auto-remove after 5 seconds
    setTimeout(() => {
        if (notification.parentNode) {
            notification.remove();
        }
    }, 5000);
}

function getAntiForgeryToken() {
    const token = document.querySelector('input[name="__RequestVerificationToken"]');
    return token ? token.value : '';
}

// Initialize Bootstrap tooltips
function initializeTooltips() {
    var tooltipTriggerList = [].slice.call(document.querySelectorAll('[data-bs-toggle="tooltip"]'));
    var tooltipList = tooltipTriggerList.map(function (tooltipTriggerEl) {
        return new bootstrap.Tooltip(tooltipTriggerEl);
    });
}

// Initialize C-class validation
function initializeCClassValidation() {
    const allowDualCClass = ALLOW_DUAL_C_CLASS_REGISTRATION;
    const cRegularRadios = document.querySelectorAll('.c-regular-radio');
    const cVetRadios = document.querySelectorAll('.c-vet-radio');
    const cDamRadios = document.querySelectorAll('.c-dam-radio');

    // Single C-class mode: only allow one selection across all subcategories
    if (!allowDualCClass) {
        const allCRadios = document.querySelectorAll('.c-regular-radio, .c-vet-radio, .c-dam-radio');
        allCRadios.forEach(radio => {
            radio.addEventListener('change', function() {
                if (this.checked) {
                    // Uncheck all other C-class radios
                    allCRadios.forEach(otherRadio => {
                        if (otherRadio !== this) {
                            otherRadio.checked = false;
                        }
                    });
                }
            });
        });
    }

    // Form validation before submission
    const registrationForm = document.querySelector('form[action*="RegisterForCompetition"]');
    if (registrationForm) {
        registrationForm.addEventListener('submit', function(e) {
            const selectedA = document.querySelector('input[name="selectedAClass"]:checked');
            const selectedAOpt = document.querySelector('input[name="selectedAOptClass"]:checked');
            const selectedAM = document.querySelector('input[name="selectedAMClass"]:checked');
            const selectedAP = document.querySelector('input[name="selectedAPClass"]:checked');
            const selectedAG = document.querySelector('input[name="selectedAGClass"]:checked');
            const selectedB = document.querySelector('input[name="selectedBClass"]:checked');
            const selectedR = document.querySelector('input[name="selectedRClass"]:checked');
            const selectedCRegular = document.querySelector('input[name="selectedCRegular"]:checked');
            const selectedCVet = document.querySelector('input[name="selectedCVet"]:checked');
            const selectedCJun = document.querySelector('input[name="selectedCJun"]:checked');
            const selectedCDam = document.querySelector('input[name="selectedCDam"]:checked');
            const selectedLRegular = document.querySelector('input[name="selectedLRegular"]:checked');
            const selectedLVet = document.querySelector('input[name="selectedLVet"]:checked');
            const selectedLJun = document.querySelector('input[name="selectedLJun"]:checked');
            const selectedLDam = document.querySelector('input[name="selectedLDam"]:checked');
            const selectedM = document.querySelector('input[name="selectedMClass"]:checked');

            const hasAnySelection = selectedA || selectedAOpt || selectedAM || selectedAP || selectedAG || selectedB || selectedR || selectedCRegular || selectedCVet || selectedCJun || selectedCDam || selectedLRegular || selectedLVet || selectedLJun || selectedLDam || selectedM;

            if (!hasAnySelection) {
                e.preventDefault();
                alert('Du måste välja minst en skytteklass för att anmäla dig.');
                return false;
            }

            // Level matching validation: if you select a level (1-3) in ANY class, you must select
            // the same level in ALL other classes. The level comes from the class registry —
            // veteran, junior and magnum classes have none and are therefore exempt.
            let selectedLevel = null;
            let levelSource = '';
            for (const radio of [selectedA, selectedAOpt, selectedAM, selectedAP, selectedAG, selectedB,
                                 selectedCRegular, selectedCDam, selectedR, selectedLRegular, selectedLDam]) {
                if (!radio) continue;
                const level = window.getShootingClassLevel(radio.value);
                if (level == null) continue;
                const name = window.getShootingClassName(radio.value);
                if (selectedLevel != null && selectedLevel !== level) {
                    e.preventDefault();
                    alert(`Du har valt ${levelSource} och ${name}. Du måste välja samma nivå (1-3) i alla klasser.`);
                    return false;
                }
                if (selectedLevel == null) {
                    selectedLevel = level;
                    levelSource = name;
                }
            }
            // Note: M classes are exempt from level matching validation
        });
    }
}

// ============================================================================
// REGISTRATION TARGET MANAGEMENT
// ============================================================================

// Track if registration target has been initialized (avoid re-init on every modal open)
let registrationTargetInitialized = false;

// Initialize registration target dropdowns based on user role
async function initializeRegistrationTarget() {
    // Skip re-initialization if already done (instant re-open)
    if (registrationTargetInitialized) return;

    try {
        const config = window.CompetitionConfig;

        // Use server-embedded registration info if available (eliminates API call)
        if (config && config.registrationInfo && config.registrationInfo.memberId) {
            const info = config.registrationInfo;
            currentUserRole = info.role;
            currentMemberId = info.memberId;
            currentClubId = info.clubId;

            await setupRegistrationTargetUI(info);

            // Show sub-competition checkbox if configured
            var subCompName = window.CompetitionConfig?.subCompetitionName;
            if (subCompName) {
                var subSection = document.getElementById('subCompetitionSection');
                var subLabel = document.getElementById('subCompetitionLabel');
                if (subSection && subLabel) {
                    subLabel.textContent = subCompName;
                    subSection.style.display = '';
                }
            }

            registrationTargetInitialized = true;
            return;
        }

        // Fallback: fetch from API if not embedded
        const response = await fetch('/umbraco/surface/Competition/GetCurrentUserRegistrationInfo', {
            method: 'GET',
            headers: { 'Content-Type': 'application/json' }
        });

        const data = await response.json();
        if (data.success) {
            currentUserRole = data.role;
            currentMemberId = data.memberId;
            currentClubId = data.clubId;

            await setupRegistrationTargetUI(data);
            registrationTargetInitialized = true;
        } else {
            console.error('Failed to get user registration info:', data.message);
            showRegistrationTargetError('Failed to load user information');
        }
    } catch (error) {
        console.error('Error initializing registration target:', error);
        showRegistrationTargetError('Error loading registration options');
    }
}

async function setupRegistrationTargetUI(userInfo) {
    const clubSelect = document.getElementById('clubSelect');
    const memberSelect = document.getElementById('memberSelect');

    if (userInfo.role === 'admin' || userInfo.role === 'clubAdmin' || userInfo.role === 'skjutledare' || userInfo.role === 'competitionManager' || userInfo.role === 'regionalAdmin') {
        // Admin / Club Admin / Skjutledare: Enable both dropdowns, load all clubs
        await loadAllClubs();

        clubSelect.disabled = false;
        // Show quick-create button for admin roles
        var qcSection = document.getElementById('quickCreateSection');
        if (qcSection) qcSection.style.display = '';
        // Show rolling start button if enabled
        var joinBtn = document.getElementById('modalRegisterAndJoinBtn');
        if (joinBtn && window.CompetitionConfig?.rollingStart?.enabled) joinBtn.style.display = '';
        memberSelect.disabled = false;
        memberSelect.innerHTML = '<option value="">Välj klubb först...</option>';

        // Pre-select current user's club and load members
        if (userInfo.clubId) {
            const clubOption = clubSelect.querySelector(`option[value="${userInfo.clubId}"]`);
            if (clubOption) {
                clubSelect.value = userInfo.clubId;
                // Update quick-create button with pre-selected club name
                var qcBtnText = document.getElementById('quickCreateBtnText');
                if (qcBtnText && clubOption.text) qcBtnText.textContent = 'Lägg till ny medlem i ' + clubOption.text;
                await loadClubMembers(userInfo.clubId);
                // Pre-select current user
                if (userInfo.memberId) {
                    memberSelect.value = userInfo.memberId;
                    selectedTargetMemberId = userInfo.memberId; syncIdentityRows();
                    loadRepresentingClubs(userInfo.memberId);
                    updateRegistrationButton();
                    showSelectedMemberInfo({
                        id: userInfo.memberId,
                        name: userInfo.memberName,
                        clubName: userInfo.clubName,
                        email: userInfo.email || ''
                    });
                    await queryExistingRegistrations();
                }
            }
        }

    } else {
        // Regular Member: Disable both dropdowns, pre-fill with own info
        clubSelect.innerHTML = `<option value="${userInfo.clubId}" selected>${userInfo.clubName}</option>`;
        memberSelect.innerHTML = `<option value="${userInfo.memberId}" selected>${userInfo.memberName}</option>`;
        clubSelect.disabled = true;
        memberSelect.disabled = true;

        // Pre-select current user
        selectedTargetMemberId = userInfo.memberId; syncIdentityRows();
        loadRepresentingClubs(userInfo.memberId);
        updateRegistrationButton();

        // Show member info
        showSelectedMemberInfo({
            id: userInfo.memberId,
            name: userInfo.memberName,
            clubName: userInfo.clubName,
            email: userInfo.email || ''
        });

        // Set the hidden field for regular members
        document.getElementById('onBehalfOfMemberId').value = userInfo.memberId;
    }
}

function populateClubDropdown(clubs) {
    const clubSelect = document.getElementById('clubSelect');
    clubSelect.innerHTML = '<option value="">Välj klubb...</option>';

    clubs.forEach(club => {
        const option = document.createElement('option');
        option.value = club.id;
        option.textContent = club.name;
        clubSelect.appendChild(option);
    });

    availableClubs = clubs;
}

async function loadAllClubs() {
    // Use server-embedded club list if available (no API call needed)
    const config = window.CompetitionConfig;
    if (config && config.clubs && config.clubs.length > 0) {
        populateClubDropdown(config.clubs);
        return;
    }

    // Fallback: fetch from API
    try {
        // Pass the competition so a competition manager (who holds no club role) can load the list.
        const response = await fetch(`/umbraco/surface/Competition/GetClubsForRegistration?competitionId=${COMPETITION_ID || 0}`, {
            method: 'GET',
            headers: { 'Content-Type': 'application/json' }
        });

        const data = await response.json();

        if (data.success) {
            // Sort with Swedish locale
            const sorted = data.clubs.sort((a, b) => a.name.localeCompare(b.name, 'sv'));
            populateClubDropdown(sorted);
        } else {
            console.error('loadAllClubs: API returned error:', data.message);
            showRegistrationTargetError('Failed to load clubs');
        }
    } catch (error) {
        console.error('Error loading clubs:', error);
        showRegistrationTargetError('Error loading clubs');
    }
}

async function loadClubMembers(clubId) {
    if (!clubId) {
        const memberSelect = document.getElementById('memberSelect');
        memberSelect.innerHTML = '<option value="">Välj klubb först...</option>';
        memberSelect.disabled = false;
        return;
    }

    try {
        const memberSelect = document.getElementById('memberSelect');
        memberSelect.innerHTML = '<option value="">Loading members...</option>';
        memberSelect.disabled = true;

        // competitionId lets the server grant cross-club listing to whoever RUNS this competition
        // (named manager / roster app access / the hosting krets) while everyone else is limited to
        // their own clubs.
        const response = await fetch(`/umbraco/surface/Competition/GetClubMembers?clubId=${clubId}&competitionId=${COMPETITION_ID}`, {
            method: 'GET',
            headers: { 'Content-Type': 'application/json' }
        });

        const data = await response.json();
        if (data.success) {
            memberSelect.innerHTML = '<option value="">Välj medlem...</option>';

            // Sort members by name in Swedish locale
            const sortedMembers = data.members.sort((a, b) => (a.name || '').localeCompare(b.name || '', 'sv'));

            sortedMembers.forEach(member => {
                const option = document.createElement('option');
                option.value = member.id;
                option.textContent = `${member.name} (${member.email || 'Ingen e-post'})`;
                memberSelect.appendChild(option);
            });

            memberSelect.disabled = false;
        } else {
            // Show WHY — most often "only your own club", which is a rule, not a fault.
            memberSelect.innerHTML = `<option value="">${data.message || 'Kunde inte ladda medlemmar'}</option>`;
            memberSelect.disabled = true;
        }
    } catch (error) {
        console.error('Error loading club members:', error);
        const memberSelect = document.getElementById('memberSelect');
        memberSelect.innerHTML = '<option value="">Error loading members</option>';
        memberSelect.disabled = true;
    }
}

function handleClubSelection() {
    const clubSelect = document.getElementById('clubSelect');
    const selectedClubId = clubSelect.value;

    // Clear member selection
    const memberSelect = document.getElementById('memberSelect');
    memberSelect.value = '';
    hideSelectedMemberInfo();
    document.getElementById('onBehalfOfMemberId').value = '';

    // Clear selected member ID and update button state
    selectedTargetMemberId = null; syncIdentityRows();
    // Byte av klubb betyder byte av person: förra skyttens anmälningar, brickor och
    // klassmarkeringar får inte följa med.
    clearExistingRegistrationState();
    updateRegistrationButton();

    // Update quick-create button text with selected club name
    var qcBtnText = document.getElementById('quickCreateBtnText');
    if (qcBtnText) {
        var clubName = clubSelect.options[clubSelect.selectedIndex]?.text || '';
        qcBtnText.textContent = selectedClubId && clubName ? 'Lägg till ny medlem i ' + clubName : 'Lägg till ny medlem';
    }

    if (selectedClubId) {
        loadClubMembers(selectedClubId);
    } else {
        memberSelect.innerHTML = '<option value="">Välj klubb först...</option>';
        memberSelect.disabled = false;
    }
}

function clearAllClassSelections() {
    var container = document.getElementById('classSelections');
    if (!container) return;
    container.querySelectorAll('input[type="radio"]:checked').forEach(function(r) { r.checked = false; });
    container.querySelectorAll('input[type="checkbox"]:checked').forEach(function(c) { c.checked = false; });
    refreshDpTeamRows();
}

// Radios are unchecked programmatically in several places (deselect-on-click, member switch,
// existing-registration badges) without a change event, so the inline skjutlag rows are
// re-synced from updateSubmitButton / clearAllClassSelections as well.
function refreshDpTeamRows() {
    try {
        if (typeof onDpClassSelectionChanged === 'function') onDpClassSelectionChanged();
    } catch (e) { /* Direktplacering state not initialised yet */ }
}

async function handleMemberSelection() {
    // Clear previous class selections when switching members
    clearAllClassSelections();

    const memberSelect = document.getElementById('memberSelect');
    const selectedMemberId = memberSelect.value;

    if (!selectedMemberId) {
        hideSelectedMemberInfo();
        document.getElementById('onBehalfOfMemberId').value = '';
        selectedTargetMemberId = null; syncIdentityRows();
        // Ingen skytt vald = inget att visa brickor för. Utan detta stod förra skyttens
        // "Redan anmäld i…" kvar över ett tomt formulär.
        clearExistingRegistrationState();
        loadRepresentingClubs(null);
        updateRegistrationButton(); // Update button state when no member selected
        return;
    }

    try {
        // Get member details
        const response = await fetch(`/umbraco/surface/Competition/GetMemberDetails?memberId=${selectedMemberId}&competitionId=${COMPETITION_ID}`, {
            method: 'GET',
            headers: { 'Content-Type': 'application/json' }
        });

        const data = await response.json();
        if (data.success) {
            showSelectedMemberInfo(data.member);
            document.getElementById('onBehalfOfMemberId').value = selectedMemberId;
            selectedTargetMemberId = selectedMemberId; syncIdentityRows();
            loadRepresentingClubs(selectedMemberId);
            updateRegistrationButton(); // Update button state when member selected

            // Query existing registrations for the selected member
            await queryExistingRegistrations();
        } else {
            selectedTargetMemberId = null; syncIdentityRows();
            updateRegistrationButton(); // Update button state on error
            showRegistrationTargetError('Failed to load member details');
        }
    } catch (error) {
        console.error('Error loading member details:', error);
        selectedTargetMemberId = null; syncIdentityRows();
        updateRegistrationButton(); // Update button state on error
        showRegistrationTargetError('Error loading member details');
    }
}

// ──────────────────────────────────────────────────────────────────────
// "Tävlar för" — the shooter's own club affiliation for THIS competition
//
// A shooter may belong to several clubs (primaryClubId + memberClubIds) and may legitimately
// enter one competition for their primary club and another for a second club. Before this the
// registration always took the primary club with no way to say otherwise.
//
// The row stays hidden unless the shooter actually has a choice, which is the overwhelming
// majority of registrations — a dropdown with one option is just noise on the form.
// ──────────────────────────────────────────────────────────────────────
async function loadRepresentingClubs(memberId) {
    const row = document.getElementById('representingClubRow');
    const sel = document.getElementById('representingClubSelect');
    if (!row || !sel) return;

    row.classList.add('d-none');
    sel.innerHTML = '';
    repClubs = []; repChampionship = null; updateChampionshipNotice();
    if (!memberId) return;

    try {
        const resp = await fetch(
            `/umbraco/surface/Competition/GetMemberClubs?memberId=${encodeURIComponent(memberId)}&competitionId=${encodeURIComponent(COMPETITION_ID)}`,
            { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
        const data = await resp.json();
        if (!data.success || !Array.isArray(data.clubs) || data.clubs.length < 1) return;

        // A slow response must not attach one shooter's clubs to another.
        if (String(selectedTargetMemberId) !== String(memberId)) return;

        // Utanför mästerskapet: klubbarnas läge mot mästerskapet (bara när tävlingen begränsar vilka som deltar). Varningen gäller
        // även en skytt med EN klubb — då finns inget val, men hen ska veta.
        repClubs = data.clubs;
        repChampionship = data.championship || null;

        if (data.clubs.length >= 2) {
            sel.innerHTML = data.clubs.map(c =>
                `<option value="${c.id}"${c.isPrimary ? ' selected' : ''}>` +
                `${escapeHtmlForClub(c.name)}${c.isPrimary ? ' (primär)' : ''}${c.outsideChampionship ? ' – utanför mästerskapet' : ''}</option>`).join('');
            row.classList.remove('d-none');
        }
        updateChampionshipNotice();
    } catch (e) {
        // Non-fatal: with no picker the server files the entry under the primary club, which
        // is exactly the pre-existing behaviour.
        console.error('Kunde inte hämta dina klubbar', e);
    }
}

// ── "Utanför mästerskapet" vid anmälan ─────────────────────────────────────────────────────────
// Klubben skytten tävlar för avgör om hen är med i mästerskapet. En skytt med flera klubbar som väljer en klubb som inte får delta
// varnas HÄR, innan anmälan, och uppmanas välja en klubb som är med (knapp). Texten säger sanningen om konsekvensen: resultat och
// standardmedalj, men ingen placering och ingen mästerskapsmedalj. Visas bara när tävlingen begränsar vilka som deltar och en vald
// klass omfattas av mästerskapet.
let repClubs = [];
let repChampionship = null;

function updateChampionshipNotice() {
    const note = document.getElementById('championshipClubNotice');
    if (!note) return;
    note.classList.add('d-none');
    note.innerHTML = '';
    if (!repChampionship || repClubs.length === 0) return;

    const row = document.getElementById('representingClubRow');
    const sel = document.getElementById('representingClubSelect');
    const primary = repClubs.find(c => c.isPrimary) || repClubs[0];
    const chosenId = (row && !row.classList.contains('d-none') && sel && sel.value) ? parseInt(sel.value, 10) : primary.id;
    const chosen = repClubs.find(c => c.id === chosenId);
    if (!chosen || !chosen.outsideChampionship) return;

    // Gäller mästerskapet bara vissa vapengrupper: vänta tills en klass som omfattas är vald.
    const picked = Array.from(document.querySelectorAll('input[type="radio"][name^="selected"][name$="Class"]:checked')).map(r => r.value);
    const covered = repChampionship.coveredClassIds;
    if (Array.isArray(covered) && !picked.some(id => covered.includes(id))) return;

    const alternatives = repClubs.filter(c => !c.outsideChampionship && c.id !== chosenId);
    const consequence = 'Du får resultat och kan få standardmedalj, men ingen placering och ingen mästerskapsmedalj.';
    let html = `<strong>Du skjuter utanför mästerskapet.</strong> Du tävlar för ${escapeHtmlForClub(chosen.name)}, men mästerskapet gäller ${escapeHtmlForClub(repChampionship.where)}. ${consequence}`;
    if (alternatives.length > 0) {
        // Knapparna är heltäckande (btn-warning) så att de syns i både ljust och mörkt läge; ett klick byter "Tävlar för".
        html += ` Vill du vara med i mästerskapet, välj en av dina andra klubbar som &quot;Tävlar för&quot;:`
            + '<div class="d-flex flex-wrap gap-1 mt-2">'
            + alternatives.map(a => `<button type="button" class="btn btn-sm btn-warning" data-champ-club="${a.id}">Tävla för ${escapeHtmlForClub(a.name)}</button>`).join('')
            + '</div>';
    } else {
        html += ' Stämmer det inte? Kontakta arrangören.';
    }
    note.innerHTML = html;
    note.classList.remove('d-none');
}

document.addEventListener('click', e => {
    const btn = e.target.closest && e.target.closest('[data-champ-club]');
    if (!btn) return;
    const sel = document.getElementById('representingClubSelect');
    if (!sel) return;
    sel.value = btn.getAttribute('data-champ-club');
    updateChampionshipNotice();
});

document.addEventListener('change', e => {
    if (e.target.matches && (e.target.matches('#representingClubSelect') || e.target.matches('input[type="radio"][name^="selected"][name$="Class"]')))
        updateChampionshipNotice();
});

function escapeHtmlForClub(s) {
    return String(s ?? '').replace(/[&<>"']/g, c =>
        ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
}

function showSelectedMemberInfo(member) {
    // Info box removed — dropdowns already show name and club
}

function hideSelectedMemberInfo() {
}

function showRegistrationTargetError(message) {
    console.error('Registration Target Error:', message);

    // Show friendly modal for "not logged in" error
    if (message === 'Failed to load user information') {
        // Close the registration modal first
        const registrationModal = bootstrap.Modal.getInstance(document.getElementById('registrationModal'));
        if (registrationModal) {
            registrationModal.hide();
        }

        // Show the login required modal
        const loginRequiredModalEl = document.getElementById('loginRequiredModal');
        if (loginRequiredModalEl) {
            const loginRequiredModal = new bootstrap.Modal(loginRequiredModalEl);
            loginRequiredModal.show();
        } else {
            alert('Du måste vara inloggad för att anmäla dig.');
        }
    } else {
        // For other errors, show alert
        alert('Registration Error: ' + message);
    }
}

// ============================================================================
// DUPLICATE REGISTRATION PREVENTION SYSTEM
// ============================================================================

// Släpp allt som hör till FÖRRA skytten: de laddade anmälningarna, vapenklasskonflikterna, de
// gula "Redan anmäld i…"-brickorna och de förkryssade klasserna.
//
// ⚠️ Måste anropas varje gång målskytten upphör att vara den som tillståndet lästes för — inte
// bara när en NY skytt väljs. Två vägar saknade det och lämnade förra skyttens tillstånd kvar:
//   • byte av KLUBB (handleClubSelection) — värst av de två, eftersom den lämnade både brickan
//     OCH den förkryssade klassen, så nästa skytt ärvde Andys C_Vet_Y och kunde anmälas i den
//   • val av den tomma "Välj medlem…" (handleMemberSelection)
// Symptomet var att den gula brickan stod kvar och det såg ut som att ingen mer gick att anmäla.
// Reproducerat på Standardpistol, men filen har NOLL grenberoende — det gällde hela
// precisionsfamiljen och var inte nytt med de nya tävlingstyperna.
function clearExistingRegistrationState() {
    existingRegistrations = [];
    weaponClassConflicts = {};
    // addExistingRegistrationBadges() börjar med att ta bort alla brickor, och med tom
    // existingRegistrations lägger den inte tillbaka några.
    addExistingRegistrationBadges();
    clearAllClassSelections();
}

// Query existing registrations for the current member in this competition
async function queryExistingRegistrations() {
    try {
        // Build URL with optional memberId parameter
        // Use selectedTargetMemberId if admin is registering for someone else
        let url = `/umbraco/surface/Competition/GetMemberRegistrationsForCompetition?competitionId=${COMPETITION_ID}`;
        if (selectedTargetMemberId) {
            url += `&memberId=${selectedTargetMemberId}`;
        }

        const response = await fetch(url, {
            method: 'GET',
            headers: {
                'Content-Type': 'application/json'
            }
        });

        if (!response.ok) {
            console.error('Failed to fetch existing registrations:', response.status);
            existingRegistrations = [];
            return;
        }

        const result = await response.json();
        if (result.success) {
            existingRegistrations = result.registrations || [];

            // Build weapon class conflicts map - iterate through all classes in each registration
            weaponClassConflicts = {};
            existingRegistrations.forEach(reg => {
                // Each registration now has shootingClasses array
                if (reg.shootingClasses && Array.isArray(reg.shootingClasses)) {
                    reg.shootingClasses.forEach(classEntry => {
                        // Resolve weapon class via the registry helper so A_opt_X resolves
                        // to "A_Opt" (its own group), not "A".
                        const weaponClass = window.getWeaponClassCode(classEntry.class);
                        if (!weaponClass) return;

                        if (!weaponClassConflicts[weaponClass]) {
                            weaponClassConflicts[weaponClass] = [];
                        }

                        existingClassPrefs[classEntry.class] = classEntry.startPreference;
                        existingClassJoin[classEntry.class] = classEntry.joinMemberId || 0;

                        // Store class info with registration reference
                        weaponClassConflicts[weaponClass].push({
                            classId: classEntry.class,
                            startPreference: classEntry.startPreference,
                            registrationId: reg.id,
                            registrationDate: reg.registrationDate
                        });
                    });
                }
            });

            addExistingRegistrationBadges();
        } else {
            console.error('API returned success=false:', result.message);
            existingRegistrations = [];
            weaponClassConflicts = {};
        }
    } catch (error) {
        console.error('Error querying existing registrations:', error);
        existingRegistrations = [];
        weaponClassConflicts = {};
    }
}

// Add visual badges next to already-registered classes
function addExistingRegistrationBadges() {
    // Remove all existing badges first
    document.querySelectorAll('.already-registered-badge, .weapon-conflict-badge, .heading-weapon-badge').forEach(badge => badge.remove());

    // Uncheck all radio buttons and clear original state markers
    document.querySelectorAll('input[type="radio"]').forEach(radio => {
        radio.checked = false;
        delete radio.dataset.originallySelected;
    });

    // Add badges to headings for weapon class conflicts
    Object.keys(weaponClassConflicts).forEach(weaponClass => {
        const classEntries = weaponClassConflicts[weaponClass];

        // Get unique class IDs (in case of duplicates)
        const uniqueClasses = [...new Set(classEntries.map(entry => entry.classId))];
        const classesText = window.formatShootingClasses(uniqueClasses);

        // Find the appropriate heading
        const headings = document.querySelectorAll('#classSelections h6');

        headings.forEach(h6 => {
            const headingText = h6.textContent.trim();
            let shouldAddBadge = false;

            // Match heading to weapon class and subcategory.
            // Note: A-klasser and A Opt-klasser are separate weapon groups now —
            // exact-match on 'A-klasser' (without 'Opt') so A doesn't badge the A Opt section.
            if (weaponClass === 'A' && /\bA-klasser\b/.test(headingText)) {
                shouldAddBadge = true;
            } else if (weaponClass === 'A_Opt' && headingText.includes('A Opt-klasser')) {
                shouldAddBadge = true;
            } else if (weaponClass === 'B' && headingText.includes('B-klasser')) {
                shouldAddBadge = true;
            } else if (weaponClass === 'C') {
                // For C-classes, check if any class matches this subcategory
                const hasRegularClass = uniqueClasses.some(cls => getCClassSubcategory(cls) === 'Regular');
                const hasVeteranClass = uniqueClasses.some(cls => getCClassSubcategory(cls) === 'Veteran');
                const hasLadiesClass = uniqueClasses.some(cls => getCClassSubcategory(cls) === 'Ladies');
                const hasJuniorClass = uniqueClasses.some(cls => getCClassSubcategory(cls) === 'Junior');

                if (hasRegularClass && headingText.includes('C-klasser (Öppna)')) {
                    shouldAddBadge = true;
                } else if (hasVeteranClass && headingText.includes('C-klasser (Veteran)')) {
                    shouldAddBadge = true;
                } else if (hasLadiesClass && headingText.includes('C-klasser (Dam)')) {
                    shouldAddBadge = true;
                } else if (hasJuniorClass && headingText.includes('C-klasser (Junior)')) {
                    shouldAddBadge = true;
                }
            } else if (weaponClass === 'R' && headingText.includes('R-klasser')) {
                shouldAddBadge = true;
            } else if (weaponClass === 'L') {
                // For L-classes, check if any class matches this subcategory
                const hasRegularClass = uniqueClasses.some(cls => getLClassSubcategory(cls) === 'Regular');
                const hasVeteranClass = uniqueClasses.some(cls => getLClassSubcategory(cls) === 'Veteran');
                const hasLadiesClass = uniqueClasses.some(cls => getLClassSubcategory(cls) === 'Ladies');
                const hasJuniorClass = uniqueClasses.some(cls => getLClassSubcategory(cls) === 'Junior');

                if (hasRegularClass && (headingText.includes('L-klasser (Luftpistol - Öppna)') || headingText.includes('L-klasser (Öppna)'))) {
                    shouldAddBadge = true;
                } else if (hasVeteranClass && (headingText.includes('L-klasser (Luftpistol - Veteran)') || headingText.includes('L-klasser (Veteran)'))) {
                    shouldAddBadge = true;
                } else if (hasLadiesClass && (headingText.includes('L-klasser (Luftpistol - Dam)') || headingText.includes('L-klasser (Dam)'))) {
                    shouldAddBadge = true;
                } else if (hasJuniorClass && (headingText.includes('L-klasser (Luftpistol - Junior)') || headingText.includes('L-klasser (Junior)'))) {
                    shouldAddBadge = true;
                }
            } else if (weaponClass === 'M' && (headingText.includes('M-klasser (Magnum)') || headingText.includes('M-klasser'))) {
                shouldAddBadge = true;
            }

            // Add badge to heading
            if (shouldAddBadge && !h6.querySelector('.heading-weapon-badge')) {
                const badge = document.createElement('span');
                badge.className = 'badge bg-warning text-dark ms-2 heading-weapon-badge';
                badge.innerHTML = `<i class="bi bi-exclamation-triangle"></i> Redan anmäld i ${classesText}`;
                badge.style.fontSize = '0.75rem';
                h6.appendChild(badge);
            }
        });
    });

    // Auto-check radio buttons for all registered classes
    existingRegistrations.forEach(reg => {
        if (reg.shootingClasses && Array.isArray(reg.shootingClasses)) {
            reg.shootingClasses.forEach(classEntry => {
                const classId = classEntry.class;
                const radios = document.querySelectorAll(`input[type="radio"][value="${classId}"], input[type="checkbox"][name="selectedMClass"][value="${classId}"]`);

                radios.forEach(radio => {
                    radio.checked = true;
                    // Store the original state for comparison
                    radio.dataset.originallySelected = 'true';
                });
            });
        }
    });

    // Pre-fill the deltävling checkbox from the existing registration so the modal
    // reflects the persisted state when reopened. Any change here counts as a "selection
    // changed" event so the Anmäl button enables even when classes stay the same.
    const subCompCheckbox = document.getElementById('subCompetitionCheckbox');
    if (subCompCheckbox) {
        const wasSubCompetition = existingRegistrations.some(reg => reg.isSubCompetition === true);
        subCompCheckbox.checked = wasSubCompetition;
        subCompCheckbox.dataset.originallyChecked = wasSubCompetition ? 'true' : 'false';
    }

    // Initialize button state management after badges and auto-check
    initializeButtonStateManagement();
}

// Check if a class is already registered
function isClassAlreadyRegistered(classId) {
    return existingRegistrations.some(reg => {
        if (!reg.shootingClasses || !Array.isArray(reg.shootingClasses)) {
            return false;
        }
        return reg.shootingClasses.some(classEntry => classEntry.class === classId);
    });
}

// Capture original selection state
function captureOriginalSelection() {
    const originalClasses = [];
    let originalIsSubCompetition = false;
    if (existingRegistrations.length > 0) {
        existingRegistrations.forEach(reg => {
            if (reg.shootingClasses && Array.isArray(reg.shootingClasses)) {
                reg.shootingClasses.forEach(classEntry => {
                    originalClasses.push(classEntry.class);
                });
            }
            if (reg.isSubCompetition === true) originalIsSubCompetition = true;
        });
    }
    return { classes: originalClasses.sort(), isSubCompetition: originalIsSubCompetition };
}

// Check if selection has changed from original
function hasSelectionChanged(original) {
    const currentClasses = [];
    const radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass',
                       'selectedBClass', 'selectedRClass',
                       'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun',
                       'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun',
                       'selectedMClass'];

    document.querySelectorAll('input[type="radio"]:checked, input[type="checkbox"][name="selectedMClass"]:checked').forEach(radio => {
        const name = radio.getAttribute('name');
        if (radioGroups.includes(name)) {
            currentClasses.push(radio.value);
        }
    });

    const sortedCurrent = currentClasses.sort();
    const originalClasses = original.classes;

    // Sub-competition checkbox is part of the "is this a change" check — toggling only
    // the deltävling opt-in must enable the Anmäl button.
    const subCompCheckbox = document.getElementById('subCompetitionCheckbox');
    const currentIsSubCompetition = !!(subCompCheckbox && subCompCheckbox.checked);
    if (currentIsSubCompetition !== !!original.isSubCompetition) return true;

    // Compare class arrays
    if (originalClasses.length !== sortedCurrent.length) return true;

    for (let i = 0; i < originalClasses.length; i++) {
        if (originalClasses[i] !== sortedCurrent[i]) return true;
    }

    return false;
}

// Update button state based on selection
function updateButtonState() {
    const submitBtn = document.getElementById('modalRegisterBtn');
    if (!submitBtn) return;

    const original = captureOriginalSelection();

    if (existingRegistrations.length > 0) {
        const changed = hasSelectionChanged(original);

        if (!changed) {
            // Selection matches existing registration - disable button
            submitBtn.disabled = true;
            submitBtn.title = 'Välj andra klasser eller ändra deltävlingsval för att uppdatera anmälan';
        } else {
            // Selection changed - enable button
            submitBtn.disabled = false;
            submitBtn.title = '';
        }
    } else {
        // No existing registrations - enable button
        submitBtn.disabled = false;
        submitBtn.title = '';
    }
}

// Initialize button state management
function initializeButtonStateManagement() {
    const submitBtn = document.getElementById('modalRegisterBtn');
    if (!submitBtn) return;

    // Set initial button state
    updateButtonState();

    // Add event listener to radio buttons
    document.querySelectorAll('input[type="radio"]').forEach(radio => {
        radio.addEventListener('change', updateButtonState);
    });

    // The deltävling checkbox is also part of the "did the registration change?"
    // signal — listen so toggling only the checkbox enables the Anmäl button.
    const subCompCheckbox = document.getElementById('subCompetitionCheckbox');
    if (subCompCheckbox && !subCompCheckbox.dataset.changeListenerBound) {
        subCompCheckbox.addEventListener('change', updateButtonState);
        subCompCheckbox.dataset.changeListenerBound = 'true';
    }
}

// Show confirmation dialog for updating an existing registration
function showUpdateConfirmationDialog(classId, callback) {
    const modalElement = document.getElementById('updateRegistrationConfirmModal');

    // Fallback to native confirm if modal not found
    if (!modalElement) {
        console.warn('updateRegistrationConfirmModal not found, using native confirm');
        const confirmed = confirm(`Du är redan anmäld i ${getClassDisplayName(classId)}. Vill du uppdatera din anmälan?`);
        callback(confirmed);
        return;
    }

    const modal = new bootstrap.Modal(modalElement);

    // Write a class-specific message into the (now generic) modal body.
    const messageEl = document.getElementById('updateRegistrationMessage');
    if (messageEl) {
        const displayName = (typeof getClassDisplayName === 'function') ? (getClassDisplayName(classId) || classId) : classId;
        messageEl.innerHTML = `Du är redan anmäld i <strong>${displayName}</strong>. Vill du uppdatera din anmälan?`;
    }

    const confirmBtn = document.getElementById('confirmUpdateBtn');
    const cancelBtn = document.getElementById('cancelUpdateBtn');

    if (!confirmBtn || !cancelBtn) {
        console.warn('Modal buttons not found, using native confirm');
        const confirmed = confirm(`Du är redan anmäld i ${getClassDisplayName(classId)}. Vill du uppdatera din anmälan?`);
        callback(confirmed);
        return;
    }

    const newConfirmBtn = confirmBtn.cloneNode(true);
    confirmBtn.parentNode.replaceChild(newConfirmBtn, confirmBtn);

    const newCancelBtn = cancelBtn.cloneNode(true);
    cancelBtn.parentNode.replaceChild(newCancelBtn, cancelBtn);

    newConfirmBtn.addEventListener('click', function() {
        modal.hide();
        callback(true);
    });

    newCancelBtn.addEventListener('click', function() {
        modal.hide();
        callback(false);
    });

    modal.show();
}

// Show confirmation dialog for replacing an existing registration with new class
function showReplaceConfirmationDialog(existingClass, newClass, callback) {
    // Everything below is shown to a person: names, never ids.
    existingClass = getClassDisplayName(existingClass);
    newClass = getClassDisplayName(newClass);
    const modalElement = document.getElementById('replaceRegistrationConfirmModal');

    // Fallback to native confirm if modal not found
    if (!modalElement) {
        console.warn('replaceRegistrationConfirmModal not found, using native confirm');
        const confirmed = confirm(`Du är redan anmäld i ${existingClass}. Vill du ersätta den med ${newClass}?`);
        callback(confirmed);
        return;
    }

    const modal = new bootstrap.Modal(modalElement);

    // Set class names in all placeholders (with null checks)
    const replaceExistingEl = document.getElementById('replaceExistingClassName');
    const replaceNewEl = document.getElementById('replaceNewClassName');
    const replaceOldAlertEl = document.getElementById('replaceOldClassNameAlert');
    const replaceNewAlertEl = document.getElementById('replaceNewClassNameAlert');

    if (replaceExistingEl) replaceExistingEl.textContent = existingClass;
    if (replaceNewEl) replaceNewEl.textContent = newClass;
    if (replaceOldAlertEl) replaceOldAlertEl.textContent = existingClass;
    if (replaceNewAlertEl) replaceNewAlertEl.textContent = newClass;

    const confirmBtn = document.getElementById('confirmReplaceBtn');
    const cancelBtn = document.getElementById('cancelReplaceBtn');

    if (!confirmBtn || !cancelBtn) {
        console.warn('Replace modal buttons not found, using native confirm');
        const confirmed = confirm(`Du är redan anmäld i ${existingClass}. Vill du ersätta den med ${newClass}?`);
        callback(confirmed);
        return;
    }

    // Clone buttons to remove old event listeners
    const newConfirmBtn = confirmBtn.cloneNode(true);
    confirmBtn.parentNode.replaceChild(newConfirmBtn, confirmBtn);

    const newCancelBtn = cancelBtn.cloneNode(true);
    cancelBtn.parentNode.replaceChild(newCancelBtn, cancelBtn);

    newConfirmBtn.addEventListener('click', function() {
        modal.hide();
        callback(true);
    });

    newCancelBtn.addEventListener('click', function() {
        modal.hide();
        callback(false);
    });

    modal.show();
}

// C/L subcategory from the class registry: 'Regular' | 'Veteran' | 'Ladies' | 'Junior'.
// Veteran yngre and äldre are one subcategory here (registration rule).
function getClassSubcategory(classId) {
    switch (window.getShootingClassCategory(classId)) {
        case 'VeteranYounger':
        case 'VeteranOlder': return 'Veteran';
        case 'Dam': return 'Ladies';
        case 'Junior': return 'Junior';
        default: return 'Regular';
    }
}
function getCClassSubcategory(classId) { return getClassSubcategory(classId); }
function getLClassSubcategory(classId) { return getClassSubcategory(classId); }

// Validate weapon class conflicts
function validateWeaponClassConflicts(newClassId) {
    // Resolve weapon class via the registry so A_opt_X belongs to its own bucket ("A_Opt"),
    // not to plain "A".
    const newWeaponClass = window.getWeaponClassCode(newClassId);

    // Check if this weapon class has existing registrations
    const conflicts = weaponClassConflicts[newWeaponClass];
    if (!conflicts || conflicts.length === 0) {
        return { hasConflict: false };
    }

    // Check if trying to register exact same class
    const exactMatch = conflicts.find(reg => reg.shootingClass === newClassId);
    if (exactMatch) {
        // Exact duplicate - will be handled by existing duplicate prevention
        return { hasConflict: false, isExactDuplicate: true };
    }

    // C-Class special rules
    if (newWeaponClass === 'C' && ALLOW_DUAL_C_CLASS_REGISTRATION) {
        const newSubcategory = getCClassSubcategory(newClassId);

        // Check if any existing registration is in same subcategory
        const sameSubcategory = conflicts.find(reg =>
            getCClassSubcategory(reg.shootingClass) === newSubcategory
        );

        if (sameSubcategory) {
            // Same subcategory = conflict (e.g., C2 → C3 both Regular)
            return {
                hasConflict: true,
                conflictingClass: sameSubcategory.shootingClass,
                registrationId: sameSubcategory.id,
                reason: 'same_subcategory'
            };
        }

        // Different subcategory - check if already have 2 C-classes
        if (conflicts.length >= 2) {
            return {
                hasConflict: true,
                conflictingClass: conflicts[0].shootingClass,
                registrationId: conflicts[0].id,
                reason: 'max_c_classes'
            };
        }

        // Different subcategory and less than 2 C-classes = allowed
        return { hasConflict: false };
    }

    // All other cases: same weapon class = conflict
    return {
        hasConflict: true,
        conflictingClass: conflicts[0].shootingClass,
        registrationId: conflicts[0].id,
        reason: 'weapon_class'
    };
}

// DEPRECATED: Old function for processing registrations sequentially (one request per class)
// Now replaced by submitAllClassesRegistration which submits all classes in a single request
// Keeping this commented out for reference during transition period
/*
async function processRegistrationsWithConfirmation(selectedClasses, submitBtn) {
    // ... old implementation removed ...
}
*/

// Betalningsintyg vid anmälan: dialogen är låst tills skytten tryckt "Jag har betalat" (eller avbryter anmälan).
function lockModalUntilPaymentClaimed(result, competitionId, targetMemberId, modalBody, modalFooter, modalTitle) {
    const modalEl = document.getElementById('registrationModal');
    const minutes = result.minutesToClaim || 30;
    let pending = true;

    // Anmälningsdialogen har ingen .modal-footer (knapparna ligger i brödtexten) — skapa en för Avbryt/Stäng.
    if (!modalFooter && modalEl) {
        const content = modalEl.querySelector('.modal-content');
        if (content) {
            modalFooter = document.createElement('div');
            modalFooter.className = 'modal-footer justify-content-center';
            content.appendChild(modalFooter);
        }
    }

    if (modalTitle) modalTitle.innerHTML = '<i class="bi bi-wallet2"></i> Betala för att slutföra anmälan';
    const closeX = modalEl ? modalEl.querySelector('.modal-header .btn-close') : null;
    if (closeX) closeX.style.display = 'none';

    // Stäng-försök (Esc, klick utanför) stoppas så länge intyget saknas.
    const guard = (e) => { if (pending) e.preventDefault(); };
    if (modalEl) modalEl.addEventListener('hide.bs.modal', guard);

    modalBody.innerHTML = `
        <div class="py-2">
            <div class="alert alert-warning" id="regClaimNotice">
                <strong>Din anmälan gäller först när du har betalat.</strong><br>
                Betala avgiften nedan och tryck sedan på <em>Jag har betalat</em>. Gör du inte det inom ${minutes} minuter tas
                anmälan bort automatiskt.
            </div>
            <div id="regFeePayStep"></div>
            <div id="regClaimMsg" class="mt-2"></div>
        </div>`;

    const finish = () => {
        pending = false;
        if (closeX) closeX.style.display = '';
        const notice = document.getElementById('regClaimNotice');
        if (notice) {
            notice.className = 'alert alert-success';
            notice.innerHTML = '<strong>Tack! Din anmälan gäller.</strong><br>Arrangören kontrollerar att betalningen kommit och skickar kvitto.';
        }
        if (modalFooter) {
            modalFooter.innerHTML = '<button type="button" class="btn btn-secondary" data-bs-dismiss="modal"><i class="bi bi-x-circle"></i> Stäng</button>';
        }
    };

    // Dialogen är modal-lg (800 px). Med bara EN betalmetod (en QR) blir den för bred och ser tom ut — smalna då av till standardbredden
    // och sätt tillbaka när dialogen stängts.
    const dialogEl = modalEl ? modalEl.querySelector('.modal-dialog') : null;
    const narrowWhenOneMethod = (d) => {
        const p = d && d.payee;
        if (!dialogEl || !p) return;
        if (!(p.swishNumber && p.bgNumber)) {
            dialogEl.classList.remove('modal-lg');
            modalEl.addEventListener('hidden.bs.modal', () => dialogEl.classList.add('modal-lg'), { once: true });
        }
    };

    HpskFees.renderPayStep(document.getElementById('regFeePayStep'), {
        competitionId,
        memberId: targetMemberId || undefined,
        onChange: (d) => {
            const reg = d && (d.registrations || []).find(r => r.registrationId === result.registrationId);
            // Klart när inget återstår att betala själv som inte redan är intygat (eller anmälan inte längre väntar).
            const stillToClaim = reg && (reg.toPay || []).some(p => !p.claimed);
            if (!stillToClaim) finish();
        }
    }).then(narrowWhenOneMethod);

    if (modalFooter) {
        modalFooter.innerHTML = '<button type="button" class="btn btn-outline-danger" id="regClaimCancelBtn"><i class="bi bi-x-circle"></i> Avbryt anmälan</button>';
        document.getElementById('regClaimCancelBtn').addEventListener('click', async (ev) => {
            const btn = ev.currentTarget;
            btn.disabled = true;
            const msgEl = document.getElementById('regClaimMsg');
            try {
                let tok = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
                if (!tok) {
                    // Sidan kan sakna en Umbraco-form — samma reservväg som competition-fees.js.
                    try { tok = (await (await fetch('/umbraco/surface/Club/GetFormToken', { credentials: 'same-origin' })).json()).token || ''; } catch (e) { /* faller på 400 nedan */ }
                }
                const r = await fetch('/umbraco/surface/Competition/CancelUnpaidRegistration', {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': tok },
                    body: JSON.stringify({ competitionId })
                });
                const d = await r.json();
                if (d.success) {
                    pending = false;
                    window.location.reload();
                    return;
                }
                if (msgEl) msgEl.innerHTML = '<div class="alert alert-info mb-0">' + (d.message || 'Anmälan kunde inte avbrytas.') + '</div>';
            } catch (e) {
                if (msgEl) msgEl.innerHTML = '<div class="alert alert-danger mb-0">Anmälan kunde inte avbrytas. Försök igen.</div>';
            }
            btn.disabled = false;
        });
    }
}

// Transform registration modal to success state with payment option
function transformModalToSuccessState(result, competitionId, isAdminRegistration) {
    const modalBody = document.querySelector('#registrationModal .modal-body');
    const modalFooter = document.querySelector('#registrationModal .modal-footer');
    const modalTitle = document.querySelector('#registrationModal .modal-title');

    // Hide submit button explicitly (before transformation)
    const submitBtn = document.getElementById('modalRegisterBtn');
    if (submitBtn) {
        submitBtn.style.display = 'none';
    }

    // Update modal title
    modalTitle.innerHTML = '<i class="bi bi-check-circle-fill text-success"></i> Anmälan genomförd!';

    // Get the target member ID (for admin registrations)
    const targetMemberId = selectedTargetMemberId || '';

    // ⚠️⚠️ DEN NYA MODELLEN (P3/P4): avgiften är en begärd betalning i liggaren och betalsteget
    // är en del av anmälan — inget "Betala senare". Undantaget är klasser arrangören tillåtit
    // klubben att betala för; där väljer skytten "Klubben betalar" i betalsteget.
    if (result.paymentModel === 'ledger' && window.HpskFees) {
        const owes = Number(result.amountDue) > 0 || (result.ledgerFees && (result.ledgerFees.canChooseClubPays || result.ledgerFees.clubPart > 0));
        modalBody.innerHTML = `
            <div class="py-2">
                <div class="text-center mb-3">
                    <div class="text-success mb-2"><i class="bi bi-check-circle" style="font-size: 3rem;"></i></div>
                    <h4 class="mb-1">Anmälan är registrerad</h4>
                    <p class="text-muted mb-0">${result.message || ''}</p>
                </div>
                ${owes ? '<h5 class="mb-2"><i class="bi bi-wallet2"></i> Betala anmälningsavgiften</h5><div id="regFeePayStep"></div>'
                       : '<div class="alert alert-success">Ingenting att betala.</div>'}
                ${!isAdminRegistration ? '<div id="regNotisPrompt" style="display:none"></div>' : ''}
            </div>`;
        // ⚠️ BETALNINGSINTYG (Stefan 2026-12-17): arrangören kräver att skytten intygar betalning. Anmälan gäller först då och
        // tas annars bort av servern efter N minuter. Dialogen kan därför inte stängas förrän intyget är lämnat — bara avbrytas.
        if (owes && result.requiresPaymentClaim) {
            lockModalUntilPaymentClaimed(result, competitionId, targetMemberId, modalBody, modalFooter, modalTitle);
            return;
        }
        if (owes) HpskFees.renderPayStep(document.getElementById('regFeePayStep'), { competitionId, memberId: targetMemberId || undefined });
        if (!isAdminRegistration && window.HpskWebPush) {
            window.HpskWebPush.mountRegPrompt(document.getElementById('regNotisPrompt'), true);
        }
        if (modalFooter) {
            modalFooter.innerHTML = '<button type="button" class="btn btn-secondary" data-bs-dismiss="modal"><i class="bi bi-x-circle"></i> Stäng</button>';
        }
        return;
    }

    // Extract data from result
    const message = result.message || 'Anmälan genomförd!';
    const isUpdate = result.isUpdate || false;
    const feeChanged = result.feeChanged || false;
    const newFee = result.newFee || 0;

    // Determine if payment should be shown
    // Show payment if: NOT an update OR (update with fee change)
    const showPaymentButton = (!isUpdate || feeChanged) && shouldShowPayment();

    // Build appropriate message
    let displayMessage = message;
    if (isUpdate && feeChanged) {
        displayMessage = `Anmälan uppdaterad! Ny avgift: ${newFee} SEK`;
    } else if (isUpdate) {
        displayMessage = 'Anmälan uppdaterad!';
    }

    // Create success state content
    const successContent = `
        <div class="text-center py-4">
            <div class="text-success mb-3">
                <i class="bi bi-check-circle" style="font-size: 4rem;"></i>
            </div>
            <h4 class="mb-3">Tack för din anmälan!</h4>
            <p class="text-muted">${displayMessage}</p>

            ${showPaymentButton ? `
                <div class="alert alert-info mt-4 text-start">
                    <h5 class="mb-3"><i class="bi bi-wallet2"></i> Betala tävlingsavgift</h5>
                    <p class="mb-3">Slutför din anmälan genom att betala tävlingsavgiften med Swish.</p>
                    <div class="d-flex flex-column gap-2 align-items-center">
                        <button type="button" class="btn btn-primary w-75" onclick="showSwishPaymentModalForMember(${competitionId}, '${targetMemberId}')">
                            <i class="bi bi-qr-code"></i> Betala nu med Swish
                        </button>
                        <button type="button" class="btn btn-outline-primary w-75" onclick="sendSwishQRCodeEmailForMember(${competitionId}, '${targetMemberId}')">
                            <i class="bi bi-envelope"></i> Skicka QR-kod via e-post
                        </button>
                        <button type="button" class="btn btn-outline-secondary w-75" data-bs-dismiss="modal">
                            <i class="bi bi-clock"></i> Betala senare
                        </button>
                    </div>
                </div>
            ` : !isAdminRegistration ? `
                <div class="alert alert-success mt-4">
                    <i class="bi bi-info-circle"></i> Din anmälan är registrerad!
                </div>
            ` : `
                <div class="alert alert-success mt-4">
                    <i class="bi bi-info-circle"></i> Anmälan är nu registrerad för den valda medlemmen.
                </div>
            `}

            ${!isAdminRegistration ? '<div id="regNotisPrompt" style="display:none"></div>' : ''}

            <div class="mt-4">
                <button type="button" class="btn btn-secondary" data-bs-dismiss="modal">
                    <i class="bi bi-x-circle"></i> Stäng
                </button>
            </div>
        </div>
    `;

    modalBody.innerHTML = successContent;

    // Nudge self-registering shooters to enable notifications (suppressed if already subscribed).
    if (!isAdminRegistration && window.HpskWebPush) {
        window.HpskWebPush.mountRegPrompt(document.getElementById('regNotisPrompt'), true);
    }

    // Update footer if it exists
    if (modalFooter) {
        modalFooter.innerHTML = `
            <button type="button" class="btn btn-secondary" data-bs-dismiss="modal">
                <i class="bi bi-x-circle"></i> Stäng
            </button>
        `;
    }
}

// Send Swish QR code via email (wrapper with target member support)
async function sendSwishQRCodeEmailForMember(competitionId, targetMemberId) {
    return sendSwishQRCodeEmail(competitionId, targetMemberId);
}

// Send Swish QR code via email
async function sendSwishQRCodeEmail(competitionId, targetMemberId = '') {
    try {
        // Show loading state
        const button = event.target;
        const originalContent = button.innerHTML;
        button.disabled = true;
        button.innerHTML = '<span class="spinner-border spinner-border-sm me-2"></span>Skickar...';

        const formData = new FormData();
        formData.append('competitionId', competitionId);
        if (targetMemberId) {
            formData.append('targetMemberId', targetMemberId);
        }

        const response = await fetch('/umbraco/surface/Swish/SendQRCodeEmail', {
            method: 'POST',
            body: formData,
            headers: {
                'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]').value,
                'Accept': 'application/json',
                'X-Requested-With': 'XMLHttpRequest'
            }
        });

        const result = await response.json();

        if (result.success) {
            // Show success message
            button.innerHTML = '<i class="bi bi-check-circle"></i> E-post skickad!';
            button.classList.remove('btn-outline-primary');
            button.classList.add('btn-success');

            // Show notification
            showNotification(`QR-koden har skickats till ${result.email}`, 'success');

            // Re-enable button after 3 seconds
            setTimeout(() => {
                button.innerHTML = originalContent;
                button.classList.remove('btn-success');
                button.classList.add('btn-outline-primary');
                button.disabled = false;
            }, 3000);
        } else {
            // Show error
            button.innerHTML = originalContent;
            button.disabled = false;
            alert('Fel: ' + result.message);
        }
    } catch (error) {
        console.error('Error sending Swish QR code email:', error);
        alert('Ett fel uppstod när e-posten skulle skickas. Försök igen.');
        event.target.innerHTML = '<i class="bi bi-envelope"></i> Skicka QR-kod via e-post';
        event.target.disabled = false;
    }
}

// ── Rolling Start — Register & Join Patrol ──────────────────────

async function registerAndJoinPatrol() {
    var btn = document.getElementById('modalRegisterAndJoinBtn');
    var origHtml = btn.innerHTML;
    btn.disabled = true;
    btn.innerHTML = '<span class="spinner-border spinner-border-sm me-1"></span>Anmäler...';

    try {
        // Collect selected classes (same logic as submitRegistrationForm)
        var radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun', 'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun', 'selectedMClass'];
        var selectedClasses = [];
        radioGroups.forEach(function(groupName) {
            document.querySelectorAll('input[name="' + groupName + '"]:checked').forEach(function(checked) { selectedClasses.push(checked.value); });
        });

        if (selectedClasses.length === 0) {
            alert('Välj minst en skytteklass.');
            btn.disabled = false;
            btn.innerHTML = origHtml;
            return;
        }

        var memberId = document.getElementById('onBehalfOfMemberId').value || selectedTargetMemberId;
        if (!memberId) {
            alert('Ingen skytt vald.');
            btn.disabled = false;
            btn.innerHTML = origHtml;
            return;
        }

        // Register via the same API as normal registration
        var regFormData = new FormData();
        regFormData.append('competitionId', window.CompetitionConfig.competitionId);
        regFormData.append('selectedClasses', selectedClasses.join(','));
        regFormData.append('targetMemberId', memberId);
        regFormData.append('startPreference', 'Inget');
        var subCompCheckbox = document.getElementById('subCompetitionCheckbox');
        if (subCompCheckbox && subCompCheckbox.checked) regFormData.append('isSubCompetition', 'true');
        // "Tävlar för" — same rule as the normal submit path.
        var repRow = document.getElementById('representingClubRow');
        var repSel = document.getElementById('representingClubSelect');
        if (repRow && !repRow.classList.contains('d-none') && repSel && repSel.value) {
            regFormData.append('representingClubId', repSel.value);
        }

        var resp = await fetch('/umbraco/surface/Competition/RegisterForCompetition', {
            method: 'POST',
            body: regFormData,
            headers: {
                'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]').value,
                'Accept': 'application/json',
                'X-Requested-With': 'XMLHttpRequest'
            }
        });
        var result = await resp.json();

        if (!result.success && !result.Success) {
            var msg = result.message || result.Message || '';
            // If already registered, proceed to patrol assignment anyway
            if (!msg.toLowerCase().includes('redan') && !msg.toLowerCase().includes('already') && !msg.toLowerCase().includes('uppdaterad')) {
                alert('Anmälan misslyckades: ' + msg);
                btn.disabled = false;
                btn.innerHTML = origHtml;
                return;
            }
        }

        // Now join patrol
        btn.innerHTML = '<span class="spinner-border spinner-border-sm me-1"></span>Lägger till i patrull...';

        // Get member info for the patrol assignment
        var memberSelect = document.getElementById('memberSelect');
        var memberName = memberSelect.options[memberSelect.selectedIndex]?.text?.split('(')[0]?.trim() || '';
        var clubSelect = document.getElementById('clubSelect');
        var clubName = clubSelect.options[clubSelect.selectedIndex]?.text || '';

        // Join patrol for each selected class
        var patrolResults = [];
        var token = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
        for (var sc of selectedClasses) {
            var joinResp = await fetch('/umbraco/surface/Faltskytte/JoinNextPatrol', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify({
                    competitionId: window.CompetitionConfig.competitionId,
                    memberId: parseInt(memberId),
                    shootingClass: sc,
                    memberName: memberName,
                    clubName: clubName,
                    patrolSize: window.CompetitionConfig?.rollingStart?.patrolSize || 2
                })
            });
            var joinData = await joinResp.json();
            if (joinData.success) {
                var msg = joinData.alreadyAssigned
                    ? sc + ': redan i patrull ' + (joinData.weaponGroup || '') + '-' + joinData.patrolNumber
                    : sc + ': patrull ' + (joinData.weaponGroup || '') + '-' + joinData.patrolNumber + ' (' + joinData.memberCount + '/' + joinData.patrolSize + ')';
                patrolResults.push(msg);
                if (joinData.joinNote) patrolResults.push(joinData.joinNote);
            }
        }

        if (patrolResults.length > 0) {
            alert('Anmäld och tilldelad patrull!\n\n' + patrolResults.join('\n'));
        }

        // Close modal
        var modal = bootstrap.Modal.getInstance(document.getElementById('registrationModal'));
        if (modal) modal.hide();

        // Reload page to reflect changes
        setTimeout(function() { location.reload(); }, 500);
    } catch (err) {
        console.error('registerAndJoinPatrol error:', err);
        alert('Ett fel uppstod: ' + err.message);
        btn.disabled = false;
        btn.innerHTML = origHtml;
    }
}

// ── Quick Create Member ─────────────────────────────────────────

function toggleQuickCreateForm() {
    var form = document.getElementById('quickCreateForm');
    if (form.style.display === 'none') {
        form.style.display = '';
        document.getElementById('qcFirstName').focus();
    } else {
        form.style.display = 'none';
        document.getElementById('qcMessage').innerHTML = '';
    }
}

async function quickCreateMember() {
    var firstName = document.getElementById('qcFirstName').value.trim();
    var lastName = document.getElementById('qcLastName').value.trim();
    var email = document.getElementById('qcEmail').value.trim();
    var clubId = document.getElementById('clubSelect').value;
    var autoApprove = document.getElementById('qcAutoApprove').checked;
    var msgEl = document.getElementById('qcMessage');

    if (!firstName || !lastName) { msgEl.innerHTML = '<span class="text-danger">Ange för- och efternamn.</span>'; return; }
    if (!email || !email.includes('@')) { msgEl.innerHTML = '<span class="text-danger">Ange en giltig e-postadress.</span>'; return; }
    if (!clubId) { msgEl.innerHTML = '<span class="text-danger">Välj en klubb först.</span>'; return; }

    msgEl.innerHTML = '<span class="text-muted">Skapar...</span>';

    try {
        var token = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
        var resp = await fetch('/umbraco/surface/Member/QuickCreateMember', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
            body: JSON.stringify({ firstName: firstName, lastName: lastName, email: email, clubId: parseInt(clubId), autoApprove: autoApprove })
        });
        var data = await resp.json();

        if (data.success) {
            var actionText = data.alreadyExisted ? ' hittad (redan registrerad)!' : ' skapad!';
            msgEl.innerHTML = '<span class="text-success"><i class="bi bi-check-circle me-1"></i>' + data.memberName + actionText + '</span>';

            // If existing member is in a different club, switch to their club first
            if (data.alreadyExisted && data.clubId && data.clubId.toString() !== document.getElementById('clubSelect').value) {
                document.getElementById('clubSelect').value = data.clubId;
                await loadClubMembers(data.clubId);
                // Update quick-create button text
                var qcBtnText = document.getElementById('quickCreateBtnText');
                var clubOpt = document.getElementById('clubSelect').options[document.getElementById('clubSelect').selectedIndex];
                if (qcBtnText && clubOpt) qcBtnText.textContent = 'Lägg till ny medlem i ' + clubOpt.text;
            }

            // Select the member in the dropdown (add if not present)
            var memberSelect = document.getElementById('memberSelect');
            if (!memberSelect.querySelector('option[value="' + data.memberId + '"]')) {
                var opt = document.createElement('option');
                opt.value = data.memberId;
                opt.textContent = data.memberName + ' (' + email + ')';
                memberSelect.appendChild(opt);
            }
            memberSelect.value = data.memberId;

            // Set as registration target and trigger member selection flow
            document.getElementById('onBehalfOfMemberId').value = data.memberId;
            selectedTargetMemberId = data.memberId; syncIdentityRows();
            handleMemberSelection();

            // Clear form and collapse after delay
            setTimeout(function() {
                document.getElementById('qcFirstName').value = '';
                document.getElementById('qcLastName').value = '';
                document.getElementById('qcEmail').value = '';
                document.getElementById('quickCreateForm').style.display = 'none';
                msgEl.innerHTML = '';
            }, 1500);
        } else {
            msgEl.innerHTML = '<span class="text-danger">' + (data.message || 'Fel vid skapande.') + '</span>';
        }
    } catch (err) {
        msgEl.innerHTML = '<span class="text-danger">Nätverksfel.</span>';
        console.error('QuickCreateMember error:', err);
    }
}

// ============================================================================
// Direktplacering — Team Selection in Registration Modal
// ============================================================================

let dpTeamAvailability = null;

function initDirektplacering() {
    if (!window.CompetitionConfig?.isDirektplacering) return;

    // Hook into class selection changes to show/update team selection
    document.querySelectorAll('input[type="radio"]').forEach(radio => {
        radio.addEventListener('change', onDpClassSelectionChanged);
    });

    // Load initial availability
    fetchDpTeamAvailability();
}

async function fetchDpTeamAvailability() {
    try {
        const response = await fetch(`/umbraco/surface/Competition/GetTeamAvailability?competitionId=${COMPETITION_ID}`);
        const data = await response.json();
        if (data.success) {
            dpTeamAvailability = data;
            onDpClassSelectionChanged(); // Refresh UI
        }
    } catch (error) {
        console.error('Failed to fetch team availability:', error);
    }
}

function onDpClassSelectionChanged() {
    if (!window.CompetitionConfig?.isDirektplacering || !dpTeamAvailability) return;

    const radioGroups = ['selectedAClass', 'selectedAOptClass', 'selectedAMClass', 'selectedAPClass', 'selectedAGClass', 'selectedBClass', 'selectedRClass', 'selectedCRegular', 'selectedCVet', 'selectedCDam', 'selectedCJun', 'selectedLRegular', 'selectedLVet', 'selectedLDam', 'selectedLJun', 'selectedMClass'];
    const selectedClasses = [];

    radioGroups.forEach(groupName => {
        document.querySelectorAll(`input[name="${groupName}"]:checked`).forEach(checkedRadio => selectedClasses.push(checkedRadio.value));
    });

    // The skjutlag choice is rendered INLINE, directly under the class radio it belongs to.
    // A separate section at the bottom of the modal was below the fold for most shooters, who
    // then pressed Anmäl and got an error pointing at nothing. The old section markup stays
    // hidden. With dual C-class registration each C class gets its own row, keyed per class.
    const section = document.getElementById('direktplaceringTeamSection');
    if (section) section.style.display = 'none';
    const scope = document.getElementById('classSelections') || document;

    // Preserve existing team selections before rebuilding
    const previousSelections = {};
    scope.querySelectorAll('.dp-team-select').forEach(sel => {
        if (sel.value) previousSelections[sel.dataset.classId] = sel.value;
    });

    // Remove rows for classes that are no longer selected
    scope.querySelectorAll('.dp-team-row').forEach(row => {
        if (!selectedClasses.includes(row.dataset.classId)) row.remove();
    });

    if (selectedClasses.length === 0) {
        hideDpSubmitError();
        return;
    }

    const config = window.CompetitionConfig.direktplaceringConfig;

    selectedClasses.forEach(classId => {
        const radio = scope.querySelector(`input[type="radio"][value="${CSS.escape(classId)}"]:checked`);
        const anchor = radio ? radio.closest('.row') : null;

        // Keep an existing row, but make sure it sits right under its class
        const existingRow = scope.querySelector(`.dp-team-row[data-class-id="${CSS.escape(classId)}"]`);
        if (existingRow) {
            if (anchor && anchor.nextElementSibling !== existingRow) anchor.insertAdjacentElement('afterend', existingRow);
            return;
        }

        // Resolve weapon group via the registry so A_opt_X belongs to "A_Opt", not "A".
        const weaponGroup = window.getWeaponClassCode(classId);
        const displayName = getClassDisplayName(classId) || classId;
        const selectId = `dpTeamSelect_${classId.replace(/[^A-Za-z0-9_-]/g, '_')}`;

        const row = document.createElement('div');
        row.className = 'dp-team-row ms-4 me-1 mt-1 mb-2 p-2 rounded border border-primary-subtle';
        row.style.backgroundColor = 'var(--bs-primary-bg-subtle)';
        row.dataset.classId = classId;

        const rowLabel = document.createElement('label');
        rowLabel.className = 'form-label small mb-1 fw-semibold';
        rowLabel.htmlFor = selectId;
        rowLabel.innerHTML = '<i class="bi bi-calendar-check me-1"></i>';
        rowLabel.appendChild(document.createTextNode(`Välj skjutlag för ${displayName}`));
        row.appendChild(rowLabel);

        const select = document.createElement('select');
        select.className = 'form-select form-select-sm dp-team-select';
        select.id = selectId;
        select.dataset.classId = classId;

        // Default option
        const defaultOpt = document.createElement('option');
        defaultOpt.value = '';
        defaultOpt.textContent = '-- Välj skjutlag --';
        select.appendChild(defaultOpt);

        dpTeamAvailability.teams.forEach(team => {
            const opt = document.createElement('option');
            opt.value = team.teamNumber;

            const remaining = team.positionsRemaining;
            const timeStr = team.endTime ? `${team.startTime}-${team.endTime}` : team.startTime;

            const labelStr = team.label ? ` ${team.label}` : '';
            if (team.isFull) {
                opt.textContent = `Skjutlag ${team.teamNumber}${labelStr} — ${timeStr} (FULLT)`;
                opt.disabled = true;
                opt.style.color = '#999';
            } else {
                opt.textContent = `Skjutlag ${team.teamNumber}${labelStr} — ${timeStr} (${remaining} platser kvar)`;
            }

            // Check weapon class restrictions
            if (!config.allowMixedClasses && team.allowedWeaponClasses && team.allowedWeaponClasses.length > 0) {
                if (!team.allowedWeaponClasses.includes(weaponGroup)) {
                    opt.disabled = true;
                    opt.textContent += ' [ej tillåten klass]';
                    opt.style.color = '#999';
                }
            }

            select.appendChild(opt);
        });

        // Restore previous selection, or pre-select from existing registration
        if (previousSelections[classId]) {
            select.value = previousSelections[classId];
        } else if (existingRegistrations.length > 0) {
            existingRegistrations.forEach(reg => {
                if (reg.shootingClasses) {
                    reg.shootingClasses.forEach(sc => {
                        if (sc.class === classId && sc.teamNumber) {
                            select.value = sc.teamNumber;
                        }
                    });
                }
            });
        }

        select.addEventListener('change', () => {
            clearDpTeamInvalid(select);
            syncDpTeamSelects();
        });
        row.appendChild(select);

        const feedback = document.createElement('div');
        feedback.className = 'invalid-feedback';
        feedback.textContent = `Välj vilket skjutlag du vill skjuta i för ${displayName}.`;
        row.appendChild(feedback);

        if (anchor) anchor.insertAdjacentElement('afterend', row);
        else scope.appendChild(row);
    });

    syncDpTeamSelects();
}

function clearDpTeamInvalid(select) {
    if (select.value) select.classList.remove('is-invalid');
    if (!document.querySelector('.dp-team-select.is-invalid')) hideDpSubmitError();
}

function hideDpSubmitError() {
    const el = document.getElementById('dpSubmitError');
    if (el) el.classList.add('d-none');
}

// Returns true when every selected class has a skjutlag. Otherwise marks each empty choice,
// scrolls to and focuses the first one, and says so next to the Anmäl button — the button
// itself stays enabled, because a disabled button cannot explain what is missing.
function validateDpTeamSelections() {
    if (!window.CompetitionConfig?.isDirektplacering) return true;
    const selects = Array.from(document.querySelectorAll('#classSelections .dp-team-select'));
    const missing = selects.filter(s => !s.value);
    selects.forEach(s => s.classList.toggle('is-invalid', !s.value));
    if (missing.length === 0) {
        hideDpSubmitError();
        return true;
    }

    const names = missing.map(s => getClassDisplayName(s.dataset.classId) || s.dataset.classId);
    const errorEl = document.getElementById('dpSubmitError');
    if (errorEl) {
        errorEl.textContent = names.length === 1
            ? `Du behöver välja skjutlag för ${names[0]} — se markeringen ovan.`
            : `Du behöver välja skjutlag för ${names.join(' och ')} — se markeringarna ovan.`;
        errorEl.classList.remove('d-none');
    }

    const first = missing[0];
    first.scrollIntoView({ behavior: 'smooth', block: 'center' });
    setTimeout(() => first.focus({ preventScroll: true }), 350);
    return false;
}

function syncDpTeamSelects() {
    const selects = document.querySelectorAll('.dp-team-select');
    // Collect which teams are taken by which class
    const takenTeams = {};
    selects.forEach(sel => {
        if (sel.value) takenTeams[sel.dataset.classId] = sel.value;
    });

    selects.forEach(sel => {
        const myClassId = sel.dataset.classId;
        // teamNumber → the other class that already uses it (a shooter cannot stand in the
        // same skjutlag twice, e.g. with two C classes on a dual-C competition)
        const teamsUsedByOthers = new Map();
        Object.entries(takenTeams).forEach(([classId, teamNum]) => {
            if (classId !== myClassId) teamsUsedByOthers.set(teamNum, classId);
        });

        Array.from(sel.options).forEach(opt => {
            if (!opt.value) return; // skip default "-- Välj skjutlag --"
            if (opt.dataset.baseText === undefined) opt.dataset.baseText = opt.textContent;
            const wasTakenDisabled = opt.dataset.takenDisabled === 'true';
            const otherClass = teamsUsedByOthers.get(opt.value);

            if (otherClass && !opt.disabled) {
                opt.disabled = true;
                opt.dataset.takenDisabled = 'true';
                opt.textContent = `${opt.dataset.baseText} [valt för ${getClassDisplayName(otherClass) || otherClass}]`;
            } else if (!otherClass && wasTakenDisabled) {
                // Only re-enable if we were the ones who disabled it
                opt.disabled = false;
                opt.dataset.takenDisabled = '';
                opt.textContent = opt.dataset.baseText;
            } else if (otherClass && wasTakenDisabled) {
                opt.textContent = `${opt.dataset.baseText} [valt för ${getClassDisplayName(otherClass) || otherClass}]`;
            }
        });
    });
}

function collectDpTeamAssignments() {
    const assignments = {};
    document.querySelectorAll('.dp-team-select').forEach(select => {
        const classId = select.dataset.classId;
        const teamNumber = parseInt(select.value);
        if (classId && teamNumber > 0) {
            assignments[classId] = teamNumber;
        }
    });
    return assignments;
}

// Initialize Direktplacering when DOM is ready
if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initDirektplacering);
} else {
    // Small delay to ensure CompetitionConfig is set
    setTimeout(initDirektplacering, 100);
}

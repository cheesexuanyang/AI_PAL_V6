const FieldComponent = Formio.Components.components.field;
const ColumnsComponent = Formio.Components.components.columns;
const ButtonComponent = Formio.Components.components.button;
const TabsComponent = Formio.Components.components.tabs;
const editForm = Formio.Components.components.nested.editForm;
const Container = Formio.Components.components.container;

/**
 * Here we will derive from the base component which all Form.io form components derive from.
 *
 * @param component
 * @param options
 * @param data
 * @constructor
 */
class CheckMatrix extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
    }

    static schema() {
        return FieldComponent.schema({
            type: 'checkmatrix',
            numRows: 3,
            numCols: 3
        });
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [
            {
                label: "Label",
                tableView: true,
                key: "label",
                type: "textfield",
                input: true
            },
            {
                label: "Rows",
                tableView: true,
                key: "numRows",
                type: "number",
                input: true
            },
            {
                label: "Columns",
                tableView: true,
                key: "numCols",
                type: "number",
                input: true
            },
            {
                key: "type",
                type: "hidden"
            }
        ];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Check Matrix',
            group: 'basic',
            icon: 'fa fa-table',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: CheckMatrix.schema()
        };
    }

    get tableClass() {
        let tableClass = 'table ';
        ['striped', 'bordered', 'hover', 'condensed'].forEach((prop) => {
            if (this.component[prop]) {
                tableClass += `table-${prop} `;
            }
        });
        return tableClass;
    }

    renderCell(row, col) {
        return this.renderTemplate('input', {
            input: {
                type: 'input',
                ref: `${this.component.key}-${row}`,
                attr: {
                    id: `${this.component.key}-${row}-${col}`,
                    class: 'form-control',
                    type: 'checkbox',
                }
            }
        });
    }

    render(children) {
        let table = '<table class="table table-compressed"><tbody>';
        for (let i = 0; i < this.component.numRows; i++) {
            table += '<tr>';
            for (let j = 0; j < this.component.numCols; j++) {
                table += '<td>';
                table += this.renderCell(i, j);
                table += '</td>';
            }
            table += '</tr>';
        }
        table += '</tbody></table>';
        return super.render(table);
    }

    /**
     * After the html string has been mounted into the dom, the dom element is returned here. Use refs to find specific
     * elements to attach functionality to.
     *
     * @param element
     * @returns {Promise}
     */
    attach(element) {
        const refs = {};

        for (let i = 0; i < this.component.numRows; i++) {
            refs[`${this.component.key}-${i}`] = 'multiple';
        }

        this.loadRefs(element, refs);
        this.checks = [];
        for (let i = 0; i < this.component.numRows; i++) {
            this.checks[i] = Array.prototype.slice.call(this.refs[`${this.component.key}-${i}`], 0);

            // Attach click events to each input in the row
            this.checks[i].forEach(input => {
                this.addEventListener(input, 'click', () => this.updateValue())
            });
        }

        // Allow basic component functionality to attach like field logic and tooltips.
        return super.attach(element);
    }

    /**
     * Get the value of the component from the dom elements.
     *
     * @returns {Array}
     */
    getValue() {
        var value = [];
        for (var rowIndex in this.checks) {
            var row = this.checks[rowIndex];
            value[rowIndex] = [];
            for (var colIndex in row) {
                var col = row[colIndex];
                value[rowIndex][colIndex] = !!col.checked;
            }
        }
        return value;
    }

    /**
     * Set the value of the component into the dom elements.
     *
     * @param value
     * @returns {boolean}
     */
    setValue(value) {
        if (!value) {
            return;
        }
        for (var rowIndex in this.checks) {
            var row = this.checks[rowIndex];
            if (!value[rowIndex]) {
                break;
            }
            for (var colIndex in row) {
                var col = row[colIndex];
                if (!value[rowIndex][colIndex]) {
                    return false;
                }
                let checked = value[rowIndex][colIndex] ? 1 : 0;
                col.value = checked;
                col.checked = checked;
            }
        }
    }
}

class epfHeader extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
    }

    static customProps() {
        return {
            type: "epfHeader",
            name: "",
            headerLabel: "Header"
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [
                {
                    label: "Properties",
                    key: "properties",
                    weight: 0,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'data',
                            legend: 'Data',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "name",
                                    label: "Name",
                                    tooltip: get_tooltip("name"),
                                    labelPosition: "left-right",
                                    validate: {
                                        custom: 'var errMsg = checkFieldName(id,input); valid = errMsg ? errMsg : true',
                                    }
                                },
                                {
                                    type: "hidden",
                                    customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "headerLabel",
                                    label: "Label",
                                    tooltip: get_tooltip("headerLabel"),
                                    labelPosition: "left-right"
                                }
                            ]
                        },
                    ]
                },
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Header',
            group: 'basic',
            icon: 'fa fa-header',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfHeader.schema()
        };
    }

    render(children) {
        var template = "<h5 style='padding: 5px 0px;font-weight: bold;'>" + this.component.headerLabel + "<h5>";
        return super.render(template);
    }

}

class epfTextField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfTextField",
            name: "",
            label: "Text Field",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            fieldMask: "",
            fieldType: "C",
            maxLength: 1000,
            defValue: "",
            characterCase: "epfNormal",
            textBoxType: "epfSingleLine",
            serialNoKeyFields: "",
            docTypeField: "DOC_TYPE",
            deptCodeField: "DEPT_CODE",
            rows: 1,
            sqlDesc: "",
            brwsAssigns: "",
            brwsID: "",
            brwsKeys: "",
            brwsTarget: "",
            criteria: "",
            footerText: "",
            hideTextBox: false,
            pickOnly: false,
            verifyValue: true,
            //enabledOnAdd: true,
            //enabledOnUpdate: true,
            //mulSelBoxAdded: true,
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            visible: true,
            visibleFormula: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            onClick: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            placeHolder: "",
            min: 0,
            max: 0,
            showSpinButton: false,
            showClearButton: false,
            tabIndex: 0,
            showAsSlider: false,
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [
                {
                    label: "Properties",
                    key: "properties",
                    weight: 0,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'data',
                            legend: 'Data',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "name",
                                    label: "Name",
                                    tooltip: get_tooltip("name"),
                                    labelPosition: "left-right",
                                    validate: {
                                        custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                                    }
                                },
                                {
                                    type: "hidden",
                                    customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "label",
                                    label: "Label",
                                    tooltip: get_tooltip("label"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textarea",
                                    key: "defValue",
                                    label: "DefValue",
                                    tooltip: get_tooltip("defValue"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "textBoxType",
                                    label: "TextBoxType",
                                    tooltip: get_tooltip("textBoxType"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "SingleLine",
                                                value: "epfSingleLine",
                                            },
                                            {
                                                label: "Passsword",
                                                value: "epfPassword",
                                            },
                                            {
                                                label: "MultiLine",
                                                value: "epfMultiLine",
                                            },
                                            {
                                                label: "CodeDesc",
                                                value: "epfCodeDesc",
                                            },
                                            {
                                                label: "RunNo (OnSave)",
                                                value: "epfRunNo",
                                            },
                                            {
                                                label: "RunNo (OnAdd)",
                                                value: "epfRunNoOnAdd",
                                            },
                                            {
                                                label: "SerialNo (OnSave)",
                                                value: "epfSrlNo",
                                            },
                                            {
                                                label: "SerialNo (OnAdd)",
                                                value: "epfSrlNoOnAdd",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "serialNoKeyFields",
                                    label: "Key Fields (SerialNo)",
                                    tooltip: get_tooltip("serialNoKeyFields"),
                                    labelPosition: "left-right",
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "docTypeField",
                                    label: "Doc Type Field (RunNo)",
                                    tooltip: get_tooltip("docTypeField"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "deptCodeField",
                                    label: "Dept Code Field (RunNo)",
                                    tooltip: get_tooltip("deptCodeField"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "fieldAttr",
                                    label: "EnableModes",
                                    tooltip: get_tooltip("fieldAttr"),
                                    labelPosition: "left-right",
                                    widget: "choicesjs",
                                    multiple: true,
                                    "widget.options": {
                                        "createTag": true
                                        //"delimiter": "," // Optional: specify a delimiter if desired
                                    },
                                    data: {
                                        values: [
                                            {
                                                label: "NeutralMode",
                                                value: "Neutral",
                                            },
                                            {
                                                label: "AddMode",
                                                value: "Add",
                                            },
                                            {
                                                label: "UpdateMode",
                                                value: "Update",
                                            },
                                            {
                                                label: "DeleteMode",
                                                value: "Delete",
                                            },
                                            {
                                                label: "EnquiryMode",
                                                value: "Enquiry",
                                            },
                                            {
                                                label: "PrintMode",
                                                value: "PrintMode",
                                            },
                                            {
                                                label: "QueryMode",
                                                value: "Query",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "enableFormula",
                                    label: "EnableFormula",
                                    tooltip: get_tooltip("enableFormula"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "fieldType",
                                    label: "FieldType",
                                    tooltip: get_tooltip("fieldType"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Character",
                                                value: "C",
                                            },
                                            {
                                                label: "DateTime",
                                                value: "D",
                                            },
                                            {
                                                label: "Numeric",
                                                value: "N",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "fieldMask",
                                    label: "FieldMask",
                                    tooltip: get_tooltip("fieldMask"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "maxLength",
                                    label: "MaxLength",
                                    tooltip: get_tooltip("maxLength"),
                                    labelPosition: "left-right"
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'appearence',
                            legend: 'Appearence',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "placeHolder",
                                    label: "Placeholder",
                                    tooltip: get_tooltip("placeHolder"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "labelPosition",
                                    label: "LabelPosition",
                                    tooltip: get_tooltip("labelPosition"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "OnTop",
                                                value: "OnTop",
                                            },
                                            {
                                                label: "InLine",
                                                value: "InLine",
                                            },
                                            {
                                                label: "Floating",
                                                value: "Floating",
                                            },
                                            {
                                                label: "Hidden",
                                                value: "Hidden",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "labelAlign",
                                    label: "LabelAlign",
                                    tooltip: get_tooltip("labelAlign"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Left",
                                                value: "Left",
                                            },
                                            {
                                                label: "Center",
                                                value: "Center",
                                            },
                                            {
                                                label: "Right",
                                                value: "Right",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "labelWidth",
                                    label: "BoostrapLabelWidth",
                                    tooltip: get_tooltip("labelWidth"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "boostrapControlWidth",
                                    label: "BoostrapControlWidth",
                                    tooltip: get_tooltip("boostrapControlWidth"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "boostrapCssClass",
                                    label: "BoostrapCssClass",
                                    tooltip: get_tooltip("boostrapCssClass"),
                                    labelPosition: "left-right"
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'behaviour',
                            legend: 'Behaviour',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "showClearButton",
                                    label: "Show Clear Button",
                                    tooltip: get_tooltip("showClearButton"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "tabIndex",
                                    label: "TabIndex",
                                    tooltip: get_tooltip("tabIndex"),
                                    labelPosition: "left-right"
                                },
                            ]
                        }, {
                            type: 'fieldset',
                            key: 'numeric',
                            legend: 'Numeric',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "min",
                                    label: "Min",
                                    tooltip: get_tooltip("min"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "max",
                                    label: "Max",
                                    tooltip: get_tooltip("max"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "showSpinButton",
                                    label: "Show Spin Button",
                                    tooltip: get_tooltip("showSpinButton"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "showAsSlider",
                                    label: "Show as Slider",
                                    tooltip: get_tooltip("showAsSlider"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'codeDesc',
                            legend: 'CodeDesc',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "sqlDesc",
                                    label: "SqlDesc",
                                    tooltip: get_tooltip("sqlDesc"),
                                    labelPosition: "left-right"
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'display',
                            legend: 'Display',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "characterCase",
                                    label: "CharacterCase",
                                    tooltip: get_tooltip("characterCase"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Normal",
                                                value: "epfNormal",
                                            },
                                            {
                                                label: "Upper",
                                                value: "epfUpper",
                                            },
                                            {
                                                label: "Lower",
                                                value: "epfLower",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "rows",
                                    label: "Rows (MultiLine)",
                                    tooltip: get_tooltip("rows"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "visible",
                                    label: "Visible",
                                    tooltip: get_tooltip("visible"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "visibleFormula",
                                    label: "VisibleFormula",
                                    tooltip: get_tooltip("visibleFormula"),
                                    labelPosition: "left-right"
                                }

                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'pickList',
                            legend: 'PickList',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "brwsAssigns",
                                    label: "BrwsAssigns",
                                    tooltip: get_tooltip("brwsAssigns"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "brwsID",
                                    label: "BrwsID",
                                    tooltip: get_tooltip("brwsID"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "brwsKeys",
                                    label: "BrwsKeys",
                                    tooltip: get_tooltip("brwsKeys"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "brwsTarget",
                                    label: "BrwsTarget",
                                    tooltip: get_tooltip("brwsTarget"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "footerText",
                                    label: "FooterText",
                                    tooltip: get_tooltip("footerText"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "criteria",
                                    label: "Criteria",
                                    tooltip: get_tooltip("criteria"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "hideTextBox",
                                    label: "HideTextBox",
                                    tooltip: get_tooltip("hideTextBox"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "pickOnly",
                                    label: "PickOnly",
                                    tooltip: get_tooltip("pickOnly"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "verifyValue",
                                    label: "VerifyValue",
                                    tooltip: get_tooltip("verifyValue"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'validation',
                            legend: 'Validation',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "mandatoryCheck",
                                    label: "MandatoryCheck",
                                    tooltip: get_tooltip("mandatoryCheck"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "mandatoryFormula",
                                    label: "MandatoryFormula",
                                    tooltip: get_tooltip("mandatoryFormula"),
                                    labelPosition: "left-right"
                                }
                            ]
                        }
                    ]
                },
                {
                    key: "eventsTab",
                    label: "Events",
                    weight: 1,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'events',
                            legend: 'Events',
                            components: [

                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onChange",
                                    label: "OnChange",
                                    tooltip: get_tooltip("onChange"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onBlur",
                                    label: "OnBlur",
                                    tooltip: get_tooltip("onBlur"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onFocus",
                                    label: "OnFocus",
                                    tooltip: get_tooltip("onFocus"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onClick",
                                    label: "OnClick",
                                    tooltip: get_tooltip("onClick"),
                                    labelPosition: "left-right"
                                },
                            ]
                        }
                    ]
                }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Text Field',
            group: 'basic',
            icon: 'fa fa-terminal',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfTextField.schema()
        };
    }

    render(children) {
        if (this.component.fieldType == "N" && this.component.showAsSlider) {
            var wrapper = $('<div>');
            var container = $('<div>');

            container.dxSlider({
                value: this.component.min,
                min: this.component.min,
                max: this.component.max,
                tooltip: {
                    enabled: true,
                    format: function (value) {
                        return `${value}`;
                    },
                    showMode: "always",
                    position: "top"
                },
                label: {
                    visible: true,
                    format: function (value) {
                        return `${value}`;
                    },
                    position: "top"
                }
            });

            wrapper.append(container);
            var template = wrapper.html();
            return super.render(template);
        }
        else {
            var template = this.renderTemplate('input', {
                input: {
                    type: 'input',
                    attr: {
                        class: 'form-control',
                        type: 'textField',
                        placeholder: this.component.name,
                    }
                }
            });
            return super.render(template);
        }
    }

}

class epfNumberField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfNumberField",
            name: "",
            label: "Number Field",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            fieldMask: "",
            fieldType: "N",
            maxLength: 1000,
            defValue: "",
            characterCase: "epfNormal",
            textBoxType: "epfSingleLine",
            serialNoKeyFields: "",
            docTypeField: "DOC_TYPE",
            deptCodeField: "DEPT_CODE",
            rows: 1,
            sqlDesc: "",
            brwsAssigns: "",
            brwsID: "",
            brwsKeys: "",
            brwsTarget: "",
            criteria: "",
            footerText: "",
            hideTextBox: false,
            pickOnly: false,
            verifyValue: true,
            //enabledOnAdd: true,
            //enabledOnUpdate: true,
            //mulSelBoxAdded: true,
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            visible: true,
            visibleFormula: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            onClick: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            placeHolder: "",
            min: 0,
            max: 0,
            showSpinButton: false,
            showClearButton: false,
            tabIndex: 0,
            showAsSlider: false,
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [
                {
                    label: "Properties",
                    key: "properties",
                    weight: 0,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'data',
                            legend: 'Data',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "name",
                                    label: "Name",
                                    tooltip: get_tooltip("name"),
                                    labelPosition: "left-right",
                                    validate: {
                                        custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                                    }
                                },
                                {
                                    type: "hidden",
                                    customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "label",
                                    label: "Label",
                                    tooltip: get_tooltip("label"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textarea",
                                    key: "defValue",
                                    label: "DefValue",
                                    tooltip: get_tooltip("defValue"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "fieldAttr",
                                    label: "EnableModes",
                                    tooltip: get_tooltip("fieldAttr"),
                                    labelPosition: "left-right",
                                    widget: "choicesjs",
                                    multiple: true,
                                    "widget.options": {
                                        "createTag": true
                                        //"delimiter": "," // Optional: specify a delimiter if desired
                                    },
                                    data: {
                                        values: [
                                            {
                                                label: "NeutralMode",
                                                value: "Neutral",
                                            },
                                            {
                                                label: "AddMode",
                                                value: "Add",
                                            },
                                            {
                                                label: "UpdateMode",
                                                value: "Update",
                                            },
                                            {
                                                label: "DeleteMode",
                                                value: "Delete",
                                            },
                                            {
                                                label: "EnquiryMode",
                                                value: "Enquiry",
                                            },
                                            {
                                                label: "PrintMode",
                                                value: "PrintMode",
                                            },
                                            {
                                                label: "QueryMode",
                                                value: "Query",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "enableFormula",
                                    label: "EnableFormula",
                                    tooltip: get_tooltip("enableFormula"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "fieldMask",
                                    label: "FieldMask",
                                    tooltip: get_tooltip("fieldMask"),
                                    labelPosition: "left-right"
                                }
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'appearence',
                            legend: 'Appearence',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "placeHolder",
                                    label: "Placeholder",
                                    tooltip: get_tooltip("placeHolder"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "labelPosition",
                                    label: "LabelPosition",
                                    tooltip: get_tooltip("labelPosition"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "OnTop",
                                                value: "OnTop",
                                            },
                                            {
                                                label: "InLine",
                                                value: "InLine",
                                            },
                                            {
                                                label: "Floating",
                                                value: "Floating",
                                            },
                                            {
                                                label: "Hidden",
                                                value: "Hidden",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "labelAlign",
                                    label: "LabelAlign",
                                    tooltip: get_tooltip("labelAlign"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Left",
                                                value: "Left",
                                            },
                                            {
                                                label: "Center",
                                                value: "Center",
                                            },
                                            {
                                                label: "Right",
                                                value: "Right",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "labelWidth",
                                    label: "BoostrapLabelWidth",
                                    tooltip: get_tooltip("labelWidth"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "boostrapControlWidth",
                                    label: "BoostrapControlWidth",
                                    tooltip: get_tooltip("boostrapControlWidth"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "boostrapCssClass",
                                    label: "BoostrapCssClass",
                                    tooltip: get_tooltip("boostrapCssClass"),
                                    labelPosition: "left-right"
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'behaviour',
                            legend: 'Behaviour',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "showClearButton",
                                    label: "Show Clear Button",
                                    tooltip: get_tooltip("showClearButton"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "tabIndex",
                                    label: "TabIndex",
                                    tooltip: get_tooltip("tabIndex"),
                                    labelPosition: "left-right"
                                },
                            ]
                        }, {
                            type: 'fieldset',
                            key: 'numeric',
                            legend: 'Numeric',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "min",
                                    label: "Min",
                                    tooltip: get_tooltip("min"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "max",
                                    label: "Max",
                                    tooltip: get_tooltip("max"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "showSpinButton",
                                    label: "Show Spin Button",
                                    tooltip: get_tooltip("showSpinButton"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "showAsSlider",
                                    label: "Show as Slider",
                                    tooltip: get_tooltip("showAsSlider"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'display',
                            legend: 'Display',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "visible",
                                    label: "Visible",
                                    tooltip: get_tooltip("visible"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "visibleFormula",
                                    label: "VisibleFormula",
                                    tooltip: get_tooltip("visibleFormula"),
                                    labelPosition: "left-right"
                                }

                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'validation',
                            legend: 'Validation',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "mandatoryCheck",
                                    label: "MandatoryCheck",
                                    tooltip: get_tooltip("mandatoryCheck"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "mandatoryFormula",
                                    label: "MandatoryFormula",
                                    tooltip: get_tooltip("mandatoryFormula"),
                                    labelPosition: "left-right"
                                }
                            ]
                        }
                    ]
                },
                {
                    key: "eventsTab",
                    label: "Events",
                    weight: 1,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'events',
                            legend: 'Events',
                            components: [

                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onChange",
                                    label: "OnChange",
                                    tooltip: get_tooltip("onChange"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onBlur",
                                    label: "OnBlur",
                                    tooltip: get_tooltip("onBlur"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onFocus",
                                    label: "OnFocus",
                                    tooltip: get_tooltip("onFocus"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onClick",
                                    label: "OnClick",
                                    tooltip: get_tooltip("onClick"),
                                    labelPosition: "left-right"
                                },
                            ]
                        }
                    ]
                }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Text Field',
            group: 'basic',
            icon: 'fa fa-terminal',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfTextField.schema()
        };
    }

    render(children) {
        if (this.component.fieldType == "N" && this.component.showAsSlider) {
            var wrapper = $('<div>');
            var container = $('<div>');

            container.dxSlider({
                value: this.component.min,
                min: this.component.min,
                max: this.component.max,
                tooltip: {
                    enabled: true,
                    format: function (value) {
                        return `${value}`;
                    },
                    showMode: "always",
                    position: "top"
                },
                label: {
                    visible: true,
                    format: function (value) {
                        return `${value}`;
                    },
                    position: "top"
                }
            });

            wrapper.append(container);
            var template = wrapper.html();
            return super.render(template);
        }
        else {
            var template = this.renderTemplate('input', {
                input: {
                    type: 'input',
                    attr: {
                        class: 'form-control',
                        type: 'textField',
                        placeholder: this.component.name,
                    }
                }
            });
            return super.render(template);
        }
    }

}

class epfDateField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfDateField",
            name: "",
            label: "Date Field",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            fieldMask: "",
            fieldType: "D",
            defValue: "",
            dateTimeType: "epfDate",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            visible: true,
            visibleFormula: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            onClick: "",
            placeHolder: "",
            min: "",
            max: "",
            tabIndex: 0
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [
                {
                    label: "Properties",
                    key: "properties",
                    weight: 0,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'data',
                            legend: 'Data',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "name",
                                    label: "Name",
                                    tooltip: get_tooltip("name"),
                                    labelPosition: "left-right",
                                    validate: {
                                        custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                                    }
                                },
                                {
                                    type: "hidden",
                                    customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "label",
                                    tooltip: get_tooltip("label"),
                                    label: "Label",
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "defValue",
                                    label: "DefValue",
                                    tooltip: get_tooltip("defValue"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "fieldAttr",
                                    label: "EnableModes",
                                    tooltip: get_tooltip("fieldAttr"),
                                    labelPosition: "left-right",
                                    widget: "choicesjs",
                                    multiple: true,
                                    data: {
                                        values: [
                                            {
                                                label: "NeutralMode",
                                                value: "Neutral",
                                            },
                                            {
                                                label: "AddMode",
                                                value: "Add",
                                            },
                                            {
                                                label: "UpdateMode",
                                                value: "Update",
                                            },
                                            {
                                                label: "DeleteMode",
                                                value: "Delete",
                                            },
                                            {
                                                label: "EnquiryMode",
                                                value: "Enquiry",
                                            },
                                            {
                                                label: "PrintMode",
                                                value: "PrintMode",
                                            },
                                            {
                                                label: "QueryMode",
                                                value: "Query",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "enableFormula",
                                    label: "EnableFormula",
                                    tooltip: get_tooltip("enableFormula"),
                                    labelPosition: "left-right"
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'appearence',
                            legend: 'Appearence',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "placeHolder",
                                    label: "Placeholder",
                                    tooltip: get_tooltip("placeHolder"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "labelPosition",
                                    label: "LabelPosition",
                                    tooltip: get_tooltip("labelPosition"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "OnTop",
                                                value: "OnTop",
                                            },
                                            {
                                                label: "InLine",
                                                value: "InLine",
                                            },
                                            {
                                                label: "Floating",
                                                value: "Floating",
                                            },
                                            {
                                                label: "Hidden",
                                                value: "Hidden",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "labelAlign",
                                    label: "LabelAlign",
                                    tooltip: get_tooltip("labelAlign"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Left",
                                                value: "Left",
                                            },
                                            {
                                                label: "Center",
                                                value: "Center",
                                            },
                                            {
                                                label: "Right",
                                                value: "Right",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "labelWidth",
                                    label: "LabelWidth",
                                    tooltip: get_tooltip("labelWidth"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "boostrapControlWidth",
                                    label: "BoostrapControlWidth",
                                    tooltip: get_tooltip("boostrapControlWidth"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "boostrapCssClass",
                                    label: "BoostrapCssClass",
                                    tooltip: get_tooltip("boostrapCssClass"),
                                    labelPosition: "left-right"
                                },
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'behaviour',
                            legend: 'Behaviour',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "fieldMask",
                                    label: "FieldMask",
                                    tooltip: get_tooltip("fieldMask"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "fieldType",
                                    label: "FieldType",
                                    tooltip: get_tooltip("fieldType"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Character",
                                                value: "C",
                                            },
                                            {
                                                label: "DateTime",
                                                value: "D",
                                            },
                                            {
                                                label: "Numeric",
                                                value: "N",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "minDate",
                                    label: "Min",
                                    tooltip: get_tooltip("minDate"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "maxDate",
                                    label: "Max",
                                    tooltip: get_tooltip("maxDate"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "dateTimeType",
                                    label: "DateTimeType",
                                    tooltip: get_tooltip("dateTimeType"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "Date",
                                                value: "epfDate",
                                            },
                                            {
                                                label: "DateTime",
                                                value: "epfDateTime",
                                            },
                                            {
                                                label: "Time",
                                                value: "epfTime",
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "number",
                                    key: "tabIndex",
                                    label: "TabIndex",
                                    tooltip: get_tooltip("tabIndex"),
                                    labelPosition: "left-right"
                                }
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'display',
                            legend: 'Display',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "visible",
                                    label: "Visible",
                                    tooltip: get_tooltip("visible"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "visibleFormula",
                                    label: "VisibleFormula",
                                    tooltip: get_tooltip("visibleFormula"),
                                    labelPosition: "left-right"
                                }
                            ]
                        },
                        {
                            type: 'fieldset',
                            key: 'validation',
                            legend: 'Validation',
                            components: [
                                {
                                    input: true,
                                    tableView: true,
                                    type: "select",
                                    key: "mandatoryCheck",
                                    label: "MandatoryCheck",
                                    tooltip: get_tooltip("mandatoryCheck"),
                                    labelPosition: "left-right",
                                    widget: "html5",
                                    data: {
                                        values: [
                                            {
                                                label: "True",
                                                value: true,
                                            },
                                            {
                                                label: "False",
                                                value: false,
                                            }
                                        ]
                                    }
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "mandatoryFormula",
                                    label: "MandatoryFormula",
                                    tooltip: get_tooltip("mandatoryFormula"),
                                    labelPosition: "left-right"
                                }
                            ]
                        }
                    ]
                },
                {
                    key: "eventsTab",
                    label: "Events",
                    weight: 1,
                    components: [
                        {
                            type: 'fieldset',
                            key: 'events',
                            legend: 'Events',
                            components: [

                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onChange",
                                    label: "OnChange",
                                    tooltip: get_tooltip("onChange"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onBlur",
                                    label: "OnBlur",
                                    tooltip: get_tooltip("onBlur"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onFocus",
                                    label: "OnFocus",
                                    tooltip: get_tooltip("onFocus"),
                                    labelPosition: "left-right"
                                },
                                {
                                    input: true,
                                    tableView: true,
                                    type: "textfield",
                                    key: "onClick",
                                    label: "OnClick",
                                    tooltip: get_tooltip("onClick"),
                                    labelPosition: "left-right"
                                },
                            ]
                        }
                    ]
                }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Text Field',
            group: 'basic',
            icon: 'fa fa-terminal',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfTextField.schema()
        };
    }

    render(children) {
        var template = '<div class="input-group">'
            + '<input aria-required="false" aria - labelledby="l-eyp3dff-dateTime" id = "eyp3dff-dateTime" value = "" lang = "en" class="form-control flatpickr-input" type = "hidden" name = "data[dateTime]" ref = "input" aria - invalid="false" >'
            + '<input class="form-control form-control input" placeholder="' + this.component.name + '" tabindex="0" type="text" aria-invalid="false">'
            + '<span ref="liveRegion" class="sr-only" id="eyp3dff-liveRegion" aria-live="assertive"></span>'
            + '<div ref="suffix" class="input-group-append">'
            + '<span class="input-group-text">'
            + '<i style="" class="fa fa-calendar" ref="icon"></i>'
            + '</span>'
            + '</div>'
            + '</div>';
        return super.render(template);
    }

}

class epfSelectField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfSelectField",
            name: "",
            label: "Select Field",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            fieldMask: "",
            fieldType: "C",
            defValue: "",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            visible: true,
            visibleFormula: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            onClick: "",
            multiple: false,
            listType: "epfDropDown",
            showTextWithID: false,
            acceptCustomVal: false,
            showClearButton: false,
            searchEnabled: false,
            selectionMode: "single",
            brwsId: "",
            brwsDisplay: "",
            brwsValue: "",
            values: [
                {
                    label: "Option 1",
                    value: "option-1",
                },
                {
                    label: "Option 2",
                    value: "option-2",
                },
                {
                    label: "Option 3",
                    value: "option-3",
                }
            ],
            rows: 3,
            tabIndex: 0
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "defValue",
                            label: "DefValue",
                            tooltip: get_tooltip("defValue"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "datagrid",
                            key: "values",
                            label: "Values",
                            tooltip: get_tooltip("values"),
                            labelPosition: "left-right",
                            components: [
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "label",
                                    label: "Label",
                                },
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "value",
                                    label: "Value",
                                }
                            ],
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelAlign",
                            label: "LabelAlign",
                            tooltip: get_tooltip("labelAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "Left",
                                    },
                                    {
                                        label: "Center",
                                        value: "Center",
                                    },
                                    {
                                        label: "Right",
                                        value: "Right",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "labelWidth",
                            label: "LabelWidth",
                            tooltip: get_tooltip("labelWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "fieldMask",
                            label: "FieldMask",
                            tooltip: get_tooltip("fieldMask"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldType",
                            label: "FieldType",
                            tooltip: get_tooltip("fieldType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Character",
                                        value: "C",
                                    },
                                    {
                                        label: "DateTime",
                                        value: "D",
                                    },
                                    {
                                        label: "Numeric",
                                        value: "N",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "acceptCustomVal",
                            label: "AcceptCustomValue",
                            tooltip: get_tooltip("acceptCustomVal"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showTextWithID",
                            label: "ShowTextWithID",
                            tooltip: get_tooltip("showTextWithID"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showClearButton",
                            label: "ShowClearButton",
                            tooltip: get_tooltip("showClearButton"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "searchEnabled",
                            label: "SearchEnabled",
                            tooltip: get_tooltip("searchEnabled"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "selectionMode",
                            label: "SelectionMode(List)",
                            tooltip: get_tooltip("selectionMode"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "None",
                                        value: "none",
                                    },
                                    {
                                        label: "Single",
                                        value: "single",
                                    },
                                    {
                                        label: "Multiple",
                                        value: "multiple",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "tabIndex",
                            label: "TabIndex",
                            tooltip: get_tooltip("tabIndex"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "listType",
                            label: "ListType",
                            tooltip: get_tooltip("multiple"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "DropDown",
                                        value: "epfDropDown",
                                    },
                                    {
                                        label: "ListBox",
                                        value: "epfListBox",
                                    },
                                    {
                                        label: "TagBox",
                                        value: "epfTagBox",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "rows",
                            label: "DisplayRows(List)",
                            tooltip: get_tooltip("rows"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'browse',
                    legend: 'Browse Settings',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsId",
                            label: "BrwsID",
                            tooltip: get_tooltip("brwsId"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsDisplay",
                            label: "BrwsDisplay",
                            tooltip: get_tooltip("brwsDisplay"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsValue",
                            label: "BrwsValue",
                            tooltip: get_tooltip("brwsValue"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'validation',
                    legend: 'Validation',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "mandatoryCheck",
                            label: "MandatoryCheck",
                            tooltip: get_tooltip("mandatoryCheck"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "mandatoryFormula",
                            label: "MandatoryFormula",
                            tooltip: get_tooltip("mandatoryFormula"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBlur",
                            label: "OnBlur",
                            tooltip: get_tooltip("onBlur"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onFocus",
                            label: "OnFocus",
                            tooltip: get_tooltip("onFocus"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onClick",
                            label: "OnClick",
                            tooltip: get_tooltip("onClick"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }
        ];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Select Field',
            group: 'basic',
            icon: 'fa fa-th-list',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfSelectField.schema()
        };
    }

    render(children) {
        var wrapper = $('<div>');
        var selectElement = $('<select aria-required="false" id="ex2gpf-select" lang="en" class="form-control" type="text" name="data[select]" ref="selectContainer">');
        selectElement.append($('<option value="" disabled selected hidden">' + this.component.name + '</option>'));

        this.component.values.forEach(function (item) {
            selectElement.append($('<option value="' + item.value + '">').append($('<span>' + item.label + '</span>')));
        });
        wrapper.append(selectElement);

        var template = wrapper.html();
        return super.render(template);
    }

}

class epfCheckField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        DisableDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfCheckField",
            name: "",
            label: "Check Field",
            labelPosition: "Floating",
            captionAlign: "epfLeft",
            defValue: "",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            visible: true,
            visibleFormula: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            onClick: "",
            tabIndex: 0
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "defValue",
                            label: "DefValue",
                            tooltip: get_tooltip("defValue"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "captionAlign",
                            label: "CaptionAlign",
                            tooltip: get_tooltip("captionAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "epfRight",
                                    },
                                    {
                                        label: "Right",
                                        value: "epfLeft",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "tabIndex",
                            label: "TabIndex",
                            tooltip: get_tooltip("tabIndex"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'validation',
                    legend: 'Validation',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "mandatoryCheck",
                            label: "MandatoryCheck",
                            tooltip: get_tooltip("mandatoryCheck"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "mandatoryFormula",
                            label: "MandatoryFormula",
                            tooltip: get_tooltip("mandatoryFormula"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBlur",
                            label: "OnBlur",
                            tooltip: get_tooltip("onBlur"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onFocus",
                            label: "OnFocus",
                            tooltip: get_tooltip("onFocus"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onClick",
                            label: "OnClick",
                            tooltip: get_tooltip("onClick"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Check Field',
            group: 'basic',
            icon: 'fa fa-th-list',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfCheckField.schema()
        };
    }

    render(children) {
        var template;
        //template = '<div class="form-check">'
        //    + '<input aria-required="false" value="0" lang="en" class="form-check-input" type="checkbox" name="data[checkbox]" ref="input">'
        //    + '<label class="form-check-label">'
        //    + '<span>' + this.component.label + '</span>'
        //    + '</label>'
        //    + '</div>';

        if (this.component.captionAlign == "epfRight") {
            template = '<div class="form-check text-right">'
                + '<span class="mr-4">' + this.component.label + '</span><input type="checkbox" class="form-check-input my-0" />'
                + '</div>';
        }
        else {
            template = '<div class="form-check">'
                + ' <input type="checkbox" class="form-check-input my-0" /><span class="ml-1">' + this.component.label + '</span>'
                + '</div>';
        }

        return super.render(template);
    }

}

class epfRadioField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfRadioField",
            name: "",
            label: "Radio Field",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            inline: true,
            radioFieldType: "radio",
            defValue: "",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            visible: true,
            visibleFormula: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            onClick: "",
            boostrapCssClass: "",
            values: [
                {
                    label: "Option 1",
                    value: "option-1",
                },
                {
                    label: "Option 2",
                    value: "option-2",
                },
                {
                    label: "Option 3",
                    value: "option-3",
                }
            ],
            tabIndex: 0
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {


        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "defValue",
                            label: "DefValue",
                            tooltip: get_tooltip("defValue"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "datagrid",
                            key: "values",
                            label: "Values",
                            tooltip: get_tooltip("values"),
                            labelPosition: "left-right",
                            components: [
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "label",
                                    label: "Label",
                                },
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "value",
                                    label: "Value",
                                }
                            ],
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelAlign",
                            label: "LabelAlign",
                            tooltip: get_tooltip("labelAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "Left",
                                    },
                                    {
                                        label: "Center",
                                        value: "Center",
                                    },
                                    {
                                        label: "Right",
                                        value: "Right",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "labelWidth",
                            label: "LabelWidth",
                            tooltip: get_tooltip("labelWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "radioFieldType",
                            label: "Control Type",
                            tooltip: get_tooltip("radioFieldType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Radio Group",
                                        value: "radio",
                                    },
                                    {
                                        label: "Button Group",
                                        value: "button",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "inline",
                            label: "Radio Group Inline",
                            tooltip: get_tooltip("inline"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "tabIndex",
                            label: "TabIndex",
                            tooltip: get_tooltip("tabIndex"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'validation',
                    legend: 'Validation',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "mandatoryCheck",
                            label: "MandatoryCheck",
                            tooltip: get_tooltip("mandatoryCheck"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "mandatoryFormula",
                            label: "MandatoryFormula",
                            tooltip: get_tooltip("mandatoryFormula"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBlur",
                            label: "OnBlur",
                            tooltip: get_tooltip("onBlur"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onFocus",
                            label: "OnFocus",
                            tooltip: get_tooltip("onFocus"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onClick",
                            label: "OnClick",
                            tooltip: get_tooltip("onClick"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Select Field',
            group: 'basic',
            icon: 'fa fa-th-list',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfSelectField.schema()
        };
    }

    render(children) {
        var wrapper = $('<div>');
        var container = $('<div>');
        var count = 0;
        var name = this.component.name;

        if (this.component.radioFieldType == "button") {
            let items = [];
            this.component.values.forEach(function (item) {
                items.push({
                    id: item.value,
                    text: item.label
                });
            });

            container.dxButtonGroup({
                items: items,
                keyExpr: 'id',
                stylingMode: 'outlined',
                elementAttr: {
                    style: "display: block"
                }
            });
        }
        else {

            var cls = "form-check";
            if (this.component.inline) {
                cls = "form-check-inline";
            }

            this.component.values.forEach(function (item) {
                count += 1;
                var id = name + count;

                var formCheck = $('<div class="' + cls + '">');
                var input = $('<input class="form-check-input" type="radio" name="' + name + '" id="' + id + '" value="' + item.value + '">');
                var label = $('<label class="form-check-label" for="' + id + '">').append(item.label);

                formCheck.append(input);
                formCheck.append(label);

                container.append(formCheck);
            });
        }

        wrapper.append(container);

        var template = wrapper.html();
        return super.render(template);
    }

}

class epfColumnsField extends ColumnsComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();
    }

    static customProps() {
        return {
            type: "epfColumnsField",
            name: "",
            label: "Column Field",
            itemSeparator: "||",
            columnCount: 2,
            columnWidth: "col-6;col-6",
            columnSetting: [
                {
                    boostrapCssClass: "col-6",
                },
                {
                    boostrapCssClass: "col-6",
                }
            ],
            columnLayoutBoostrapCssClass: "",
            visible: true,
            visibleFormula: "",
            columns: [
                {
                    size: " col-6 ",
                    width: null
                },
                {
                    size: " col-6 ",
                    width: null
                }
            ]
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "hidden",
                            key: "columnCount",
                            label: "ColumnCount",
                            tooltip: get_tooltip("columnCount"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "hidden",
                            key: "columnWidth",
                            label: "ColumnWidth",
                            tooltip: get_tooltip("columnWidth"),
                            labelPosition: "left-right",
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "datagrid",
                            key: "columnSetting",
                            label: "Columns",
                            tooltip: get_tooltip("columnSetting"),
                            labelPosition: "left-right",
                            components: [
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "boostrapCssClass",
                                    label: "Column Width / CSS",
                                }
                            ],
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "columnLayoutBoostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("columnLayoutBoostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            },
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Column Field',
            group: 'basic',
            icon: 'fa fa-columns',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfColumnsField.schema()
        };
    }

    updateColumns() {
        var columnSizes = '';

        if (this.component.columnWidth != undefined) {
            columnSizes = this.component.columnWidth.split(this.component.itemSeparator);
        }

        for (var i = 0; i <= this.component.columnCount - 1; i++) {
            var colSize = "col";
            if (i <= columnSizes.length - 1) {
                colSize = columnSizes[i];
            }

            if (i > this.component.columns.length - 1) {
                this.component.columns.push({
                    components: [],
                    currentWidth: 0,
                    offset: 0,
                    pull: 0,
                    push: 0,
                    size: " " + colSize + " ",
                    width: null,
                });
                this.columns.push([]);
            }
            else {
                this.component.columns[i].size = " " + colSize + " ";
            }
        }

        // remove extra columns those greater than column columnt
        this.component.columns.splice(this.component.columnCount);
    }


    render(children) {
        if (!this.component.itemSeparator) {
            this.component.itemSeparator = "||";
            this.component.columnWidth = this.component.columnWidth.replace(/;/g, "||"); // replace old separator ";" with "||"
        }

        if (_formioBuilder && _formioBuilder.editForm
            && _formioBuilder.editForm.getComponent("columnSetting")) {
            let columnSetting = _formioBuilder.editForm.getComponent("columnSetting").getValue();
            let columnWidth = _formioBuilder.editForm.getComponent("columnWidth").getValue();
            let columnCount = _formioBuilder.editForm.getComponent("columnCount").getValue();
            if (columnSetting.length == 1 && !columnSetting[0].boostrapCssClass && columnWidth) {
                let widths = columnWidth.split(this.component.itemSeparator);
                let settings = [];
                for (let i = 0; i < columnCount; i++) {
                    let width = i < widths.length ? widths[i] : "";
                    settings.push({ boostrapCssClass: width });
                }
                _formioBuilder.editForm.getComponent("columnSetting").setValue(settings, { modified: true });
            }
            else {
                let columnCount = columnSetting.length;
                columnWidth = columnSetting.map(item => item.boostrapCssClass).join(this.component.itemSeparator);
                _formioBuilder.editForm.getComponent("columnCount").setValue(columnCount, { modified: true });
                _formioBuilder.editForm.getComponent("columnWidth").setValue(columnWidth, { modified: true });
            }
        }

        this.updateColumns();
        return super.render();
    }

}

class epfLabelField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();
    }

    static customProps() {
        return {
            type: "epfLabelField",
            name: "",
            label: "Label Field",
            labelPosition: "Floating",
            textAlign: "epfLeft",
            boostrapCssClass: "",
            visible: true,
            visibleFormula: "",
            onClick: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "textAlign",
                            label: "TextAlign",
                            tooltip: get_tooltip("textAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "epfLeft",
                                    },
                                    {
                                        label: "Right",
                                        value: "epfRight",
                                    },
                                    {
                                        label: "Middle",
                                        value: "epfMiddle",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onClick",
                            label: "OnClick",
                            tooltip: get_tooltip("onClick"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Column Field',
            group: 'basic',
            icon: 'fa fa-font',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfLabelField.schema()
        };
    }

    render(children) {
        var template = $('<div><p>' + this.component.label + '</p></div>').html();
        return super.render(template);
    }

}

class epfLiteralField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();
    }

    static customProps() {
        return {
            type: "epfLiteralField",
            name: "",
            label: "Literal Field",
            caption: "",
            fileName: "",
            literalType: "epfUserDef",
            boostrapCssClass: "",
            visible: true,
            visibleFormula: "",
            anncDisplayMode: "HorizontalScroll",
            anncCategory: "",
            height: 0,

        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "caption",
                            label: "Caption",
                            tooltip: get_tooltip("caption"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "fileName",
                            label: "FileName",
                            tooltip: get_tooltip("fileName"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "literalType",
                            label: "LiteralType",
                            tooltip: get_tooltip("literalType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "UserDef",
                                        value: "epfUserDef",
                                    },
                                    {
                                        label: "ReadFile",
                                        value: "epfReadFile",
                                    },
                                    {
                                        label: "Announcement",
                                        value: "epfAnnc",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "height",
                            label: "Height",
                            tooltip: get_tooltip("height"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                    },
                    {
                        type: 'fieldset',
                        key: 'announcement',
                        legend: 'Announcement',
                        components: [
                            {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "anncCategory",
                                label: "Category",
                                tooltip: get_tooltip(""),
                                labelPosition: "left-right",
                                dataSrc: "custom",
                                lazyLoad: true,
                                searchEnabled: true,
                                data: {
                                    custom: function () {
                                        return getCachedAnncCategories();
                                    }
                                },
                                valueProperty: "value",
                                template: "<span>{{ item.label }}</span>"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "anncDisplayMode",
                                label: "Display Mode",
                                tooltip: get_tooltip(""),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "HorizontalScroll",
                                            value: "HorizontalScroll",
                                        },
                                        {
                                            label: "VerticalScroll",
                                            value: "VerticalScroll",
                                        },
                                        {
                                            label: "Tile",
                                            value: "Tile",
                                        }
                                    ]
                                }
                            },
                        ]
                    }
                ]
            },
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Literal Field',
            group: 'basic',
            icon: 'fa fa-code',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfLiteralField.schema()
        };
    }

    escapeHtml(value) {
        if (value === null || value === undefined) {
            return "";
        }
        return String(value)
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");
    }

    renderReadFilePreview() {
        const safeFileName = this.escapeHtml(this.component.fileName || "No file selected");
        return `
            <div class="epf-literal-file-preview">
                <i class="fa fa-file-o epf-literal-file-icon" aria-hidden="true"></i>
                <div class="epf-literal-file-name">${safeFileName}</div>
            </div>
        `;
    }

    renderAnnouncementSkeleton(mode, heightPx) {
        if (mode === "VerticalScroll") {
            return `
                <div class="epf-skel-wrap" aria-hidden="true">
                    <div class="epf-skel-label">Vertical Slide</div>
                    <div class="epf-skel-vertical-stage">
                        <div class="epf-skel-slide-card">
                            <div class="epf-skel-line epf-skel-title"></div>
                            <div class="epf-skel-line"></div>
                            <div class="epf-skel-line epf-skel-short"></div>
                        </div>
                        <div class="epf-skel-slide-card epf-skel-faded">
                            <div class="epf-skel-line epf-skel-title"></div>
                            <div class="epf-skel-line"></div>
                        </div>
                    </div>
                </div>
            `;
        }

        if (mode === "Tile") {
            return `
                <div class="epf-skel-wrap" aria-hidden="true">
                    <div class="epf-skel-label">Tile</div>
                    <div class="epf-skel-tile-grid">
                        <div class="epf-skel-tile-card">
                            <div class="epf-skel-line epf-skel-title"></div>
                            <div class="epf-skel-line"></div>
                            <div class="epf-skel-line epf-skel-short"></div>
                        </div>
                        <div class="epf-skel-tile-card">
                            <div class="epf-skel-line epf-skel-title"></div>
                            <div class="epf-skel-line"></div>
                            <div class="epf-skel-line epf-skel-short"></div>
                        </div>
                        <div class="epf-skel-tile-card">
                            <div class="epf-skel-line epf-skel-title"></div>
                            <div class="epf-skel-line"></div>
                            <div class="epf-skel-line epf-skel-short"></div>
                        </div>
                    </div>
                </div>
            `;
        }

        // Default: HorizontalScroll
        return `
            <div class="epf-skel-wrap" aria-hidden="true">
                <div class="epf-skel-label">Horizontal Slide</div>
                <div class="epf-skel-horizontal-track">
                    <div class="epf-skel-slide-card epf-skel-h-active">
                        <div class="epf-skel-line epf-skel-title"></div>
                        <div class="epf-skel-line"></div>
                        <div class="epf-skel-line epf-skel-short"></div>
                    </div>
                    <div class="epf-skel-slide-card epf-skel-h-next epf-skel-faded">
                        <div class="epf-skel-line epf-skel-title"></div>
                        <div class="epf-skel-line"></div>
                    </div>
                </div>
            </div>
        `;
    }

    renderUserDefPreview(heightPx) {
        const captionHtml = this.component.caption || "";
        const heightStyle = heightPx > 0 ? `height: ${heightPx}px; min-height: ${heightPx}px;` : "min-height: 120px;";
        return `
            <div class="epf-literal-userdef-wrap" style="${heightStyle} position: relative; overflow: hidden; width: 100%; box-sizing: border-box;">
                ${captionHtml}
            </div>
        `;
    }

    render(children) {
        const literalType = this.component.literalType || "epfUserDef";
        const mode = this.component.anncDisplayMode || "HorizontalScroll";
        const heightPx = Number(this.component.height) || 0;
        let template = "";

        if (literalType === "epfUserDef") {
            template = this.renderUserDefPreview(heightPx);
        }
        else if (literalType === "epfReadFile") {
            template = this.renderReadFilePreview();
        }
        else if (literalType === "epfAnnc") {
            template = this.renderAnnouncementSkeleton(mode, heightPx);
        }
        else {
            template = `<div>${this.escapeHtml(this.component.caption || "")}</div>`;
        }

        return super.render(template);
    }

}

class epfButtonField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfButtonField",
            name: "",
            label: "Button Field",
            labelPosition: "Floating",
            buttonType: "epfNormal",
            saveOnNavigate: false,
            disableOnClickEvent: false,
            fileUploadReadOnly: false,
            brwsId: "",
            brwsAssigns: "",
            brwsTarget: "",
            mpType: 2,
            keyValues: "",
            paramKeys: "",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            visible: true,
            visibleFormula: "",
            boostrapCssClass: "",
            onClick: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            footerText: "",
            buttonLabelOk: "",
            buttonLabelCancel: "",
            criteria: "",
            tabIndex: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "buttonType",
                            label: "ButtonType",
                            tooltip: get_tooltip("buttonType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Normal",
                                        value: "epfNormal",
                                    },
                                    {
                                        label: "Add",
                                        value: "epfAdd",
                                    },
                                    {
                                        label: "Update",
                                        value: "epfUpdate",
                                    },
                                    {
                                        label: "Delete",
                                        value: "epfDelete",
                                    },
                                    {
                                        label: "Save",
                                        value: "epfSave",
                                    },
                                    {
                                        label: "MoveNext",
                                        value: "epfMoveNext",
                                    },
                                    {
                                        label: "MovePrev",
                                        value: "epfMovePrev",

                                    },
                                    {
                                        label: "HistoryBack",
                                        value: "epfHistoryBack",
                                    },
                                    {
                                        label: "MultiPick",
                                        value: "epfMultiPick",
                                    },
                                    {
                                        label: "Upload",
                                        value: "epfUpload",
                                    },
                                    {
                                        label: "PickList",
                                        value: "epfPickList",
                                    },
                                    {
                                        label: "AdditionalFields",
                                        value: "epfAddFields",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "saveOnNavigate",
                            label: "SaveOnNavigate",
                            tooltip: get_tooltip("saveOnNavigate"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "disableOnClickEvent",
                            label: "DisableOnClickEvent",
                            tooltip: get_tooltip("disableOnClickEvent"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fileUploadReadOnly",
                            label: "FileUploadReadOnly",
                            tooltip: get_tooltip("fileUploadReadOnly"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "tabIndex",
                            label: "TabIndex",
                            tooltip: get_tooltip("tabIndex"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'multipick',
                    legend: 'MultiPick/PickList',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsId",
                            label: "BrwsId",
                            tooltip: get_tooltip("brwsId"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsAssigns",
                            label: "BrwsAssigns (PickList)",
                            tooltip: get_tooltip("brwsAssigns"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsTarget",
                            label: "BrwsTarget (PickList)",
                            tooltip: get_tooltip("brwsTarget"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "mpType",
                            label: "MultiPickType",
                            tooltip: get_tooltip("mpType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OneStep",
                                        value: 1,
                                    },
                                    {
                                        label: "TwoStep",
                                        value: 2,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "keyValues",
                            label: "KeyValues",
                            tooltip: get_tooltip("keyValues"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "paramKeys",
                            label: "ParamKeys",
                            tooltip: get_tooltip("paramKeys"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "footerText",
                            label: "FooterText",
                            tooltip: get_tooltip("footerText"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "buttonLabelOk",
                            label: "ButtonLabelOk",
                            tooltip: get_tooltip("buttonLabelOk"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "buttonLabelCancel",
                            label: "ButtonLabelCancel",
                            tooltip: get_tooltip("buttonLabelCancel"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "criteria",
                            label: "Criteria",
                            tooltip: get_tooltip("criteria"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBlur",
                            label: "OnBlur",
                            tooltip: get_tooltip("onBlur"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onFocus",
                            label: "OnFocus",
                            tooltip: get_tooltip("onFocus"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onClick",
                            label: "OnClick",
                            tooltip: get_tooltip("onClick"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Button Field',
            group: 'basic',
            icon: 'fa fa-rectangle-wide',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfButtonField.schema()
        };
    }

    render(children) {
        var template = '<button lang="en" class="btn btn-primary btn-md col" type="submit" name="data[buttonField]" ref="button">'
            + this.component.label + '</button>';
        return super.render(template);
    }

}

class epfTabsField extends TabsComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();
    }

    static customProps() {
        return {
            type: "epfTabsField",
            name: "",
            label: "Tab Field",
            tabCount: 2,
            tabLabels: "Tab 1; Tab 2",
            tabSetting: [
                {
                    label: "Tab 1",
                },
                {
                    label: "Tab 2",
                }
            ],
            visible: true,
            visibleFormula: "",
            tabPagesAsDropdown: false,
            activeTabPageId: "",
            tabAlignment: 0,
            boostrapCssClass: "",
            tabCtrlType: "Tab",
            itemSeparator: "||",
            components: [
                {
                    components: [],
                    key: "epfTabsField-tab-1",
                    label: "Tab 1"
                },
                {
                    components: [],
                    key: "epfTabsField-tab-2",
                    label: "Tab 2"
                }
            ],
            onValidate: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "hidden",
                            key: "tabCount",
                            label: "TabCount",
                            tooltip: get_tooltip("tabCount"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "hidden",
                            key: "tabLabels",
                            label: "TabLabels",
                            tooltip: get_tooltip("tabLabels"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "hidden",
                            key: "tabVisibleFormulas",
                            label: "TabVisibleFormulas",
                            //tooltip: get_tooltip("tabLabels"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "datagrid",
                            key: "tabSetting",
                            label: "Tabs",
                            tooltip: get_tooltip("tabSetting"),
                            labelPosition: "left-right",
                            components: [
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "label",
                                    label: "Tab Label",
                                },
                                {
                                    input: true,
                                    type: "textfield",
                                    key: "label1",
                                    label: "Tab Visible Formulas",
                                }
                            ],
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "activeTabPageId",
                            label: "ActiveTabPageIndex",
                            tooltip: get_tooltip("activeTabPageId"),
                            labelPosition: "left-right"
                        },


                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "tabCtrlType",
                            label: "ControlType",
                            tooltip: get_tooltip("tabCtrlType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Tab",
                                        value: "Tab",
                                    },
                                    {
                                        label: "DropDown",
                                        value: "DropDown",
                                    },
                                    {
                                        label: "Accordion",
                                        value: "Accordion",
                                    },
                                    {
                                        label: "Stepper",
                                        value: "Stepper",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "tabAlignment",
                            label: "Tab Alignment",
                            tooltip: get_tooltip("tabAlignment"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Normal",
                                        value: 0,
                                    },
                                    {
                                        label: "Justify",
                                        value: 1,
                                    },
                                    {
                                        label: "Fill",
                                        value: 2,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onValidate",
                            label: "OnValidate",
                            tooltip: get_tooltip("onValidate"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Tab Field',
            group: 'basic',
            icon: 'fa fa-folder-o',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfTabsField.schema()
        };
    }

    updateTabs() {
        var name = this.component.name;
        var tabLabels = this.component.tabLabels.split(this.component.itemSeparator);
        var tabVisibleFormulas;
        if (this.component.tabVisibleFormulas) {
            tabVisibleFormulas = this.component.tabVisibleFormulas.split(this.component.itemSeparator);
        }


        for (var i = 0; i <= this.component.tabCount - 1; i++) {
            //Tab Label
            var tabLabel = "";
            if (i <= tabLabels.length - 1) {
                tabLabel = tabLabels[i];
            }
            tabLabel = tabLabel.trim();

            if (i > this.component.components.length - 1) {
                this.component.components.push({
                    components: [],
                    key: name + "-tab-" + i,
                    label: tabLabel
                });
                this.tabs.push([]);
            }
            else {
                this.component.components[i].label = tabLabel;
            }

            //Tab Formula
            if (tabVisibleFormulas) {
                var tabVisibleFormula = "";
                if (i <= tabVisibleFormulas.length - 1) {
                    tabVisibleFormula = tabVisibleFormulas[i];
                }
                tabVisibleFormula = tabVisibleFormula.trim();

                if (i > this.component.components.length - 1) {
                    this.component.components.push({
                        components: [],
                        key: name + "-tab-" + i,
                        label: tabVisibleFormula
                    });
                    this.tabs.push([]);
                }
                else {
                    this.component.components[i].label1 = tabVisibleFormula;
                }
            }

        }

        // remove extra columns those greater than column columnt
        this.component.components.splice(this.component.tabCount);
    }


    render(children) {
        if (!this.component.itemSeparator) {
            this.component.itemSeparator = "||";
            this.component.tabLabels = this.component.tabLabels.replace(/;/g, "||"); // replace old separator ";" with "||"
            if (this.component.tabVisibleFormulas) {
                this.component.tabVisibleFormulas = this.component.tabVisibleFormulas.replace(/;/g, "||"); // replace old separator ";" with "||"
            }
        }
        if (_formioBuilder && _formioBuilder.editForm
            && _formioBuilder.editForm.getComponent("tabSetting")) {
            let tabSetting = _formioBuilder.editForm.getComponent("tabSetting").getValue();
            let tabLabels = _formioBuilder.editForm.getComponent("tabLabels").getValue();
            let tabVisibleFormulas = _formioBuilder.editForm.getComponent("tabVisibleFormulas").getValue();
            let tabCount = _formioBuilder.editForm.getComponent("tabCount").getValue();
            if (tabSetting.length == 1 && !tabSetting[0].label && tabLabels) {
                let labels = tabLabels.split(this.component.itemSeparator);
                let settings = [];
                for (let i = 0; i < tabCount; i++) {
                    let label = i < labels.length ? labels[i] : "";
                    settings.push({ label: label });
                }
                _formioBuilder.editForm.getComponent("tabSetting").setValue(settings, { modified: true });

                if (tabVisibleFormulas) {
                    let formulas = tabVisibleFormulas.split(this.component.itemSeparator);
                    let settings = [];
                    for (let i = 0; i < tabCount; i++) {
                        let formula = i < formulas.length ? formulas[i] : "";
                        settings.push({ label1: formula });
                    }
                }


            }
            else {
                tabCount = tabSetting.length;
                tabLabels = tabSetting.map(item => item.label).join(this.component.itemSeparator);
                tabVisibleFormulas = tabSetting.map(item => item.label1).join(this.component.itemSeparator);
                _formioBuilder.editForm.getComponent("tabCount").setValue(tabCount, { modified: true });
                _formioBuilder.editForm.getComponent("tabLabels").setValue(tabLabels, { modified: true });
                _formioBuilder.editForm.getComponent("tabVisibleFormulas").setValue(tabVisibleFormulas, { modified: true });
            }
        }
        this.updateTabs();
        return super.render();
    }

}

class epfGridField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
    }

    static customProps() {
        return {
            type: "epfGridField",
            name: "",
            label: "",
            enableFormula: "",
            brwsId: "",
            gridType: "",
            pageSize: 10,
            showFilterRow: true,
            showGroupPanel: true,
            editRowOnClick: true,
            deleteRecord: true,
            useSQLiteCache: false,
            screenId: "",
            popupLinkScreen: true,
            saveOnNavigate: true,
            screenKeys: "",
            targetKeys: "",
            addNewRecord: true,
            displayToolbar: true,
            exportToExcel: true,
            showAsGridInMobile: false,
            showFilterOperationChooser: true,
            showCommandButtons: true,
            visible: true,
            visibleFormula: "",
            onGridAction: "",
            onAfterRender: "",
            onSelectionChanged: "",
            onAddNew: "",
            criteria: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'browseSettings',
                    legend: 'Browse Settings',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "brwsId",
                            label: "BrwsId",
                            tooltip: get_tooltip("brwsId"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "criteria",
                            label: "Criteria",
                            tooltip: get_tooltip("criteria"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "screenId",
                            label: "NavigateScrnId",
                            tooltip: get_tooltip("screenId"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "popupLinkScreen",
                            label: "PopupLinkScreen",
                            tooltip: get_tooltip("popupLinkScreen"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "saveOnNavigate",
                            label: "SaveOnNavigate",
                            tooltip: get_tooltip("saveOnNavigate"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "screenKeys",
                            label: "ScreenKeys",
                            tooltip: get_tooltip("screenKeys"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "targetKeys",
                            label: "TargetKeys",
                            tooltip: get_tooltip("targetKeys"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showAsGridInMobile",
                            label: "ShowAsGridInMobile",
                            tooltip: get_tooltip("showAsGridInMobile"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },


                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "gridType",
                            label: "GridType",
                            tooltip: get_tooltip("gridType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Brws",
                                        value: "Brws",
                                    },
                                    {
                                        label: "Editable",
                                        value: "Editable",
                                    },
                                    {
                                        label: "MultiSelect",
                                        value: "MultiSelect",
                                    },
                                    {
                                        label: "SingleSelect",
                                        value: "SingleSelect",
                                    },
                                    {
                                        label: "Navigate",
                                        value: "Navigate",
                                    }
                                ]
                            }
                        },

                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "editRowOnClick",
                            label: "EditRowOnClick",
                            tooltip: get_tooltip("editRowOnClick"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "deleteRecord",
                            label: "DeleteRecord",
                            tooltip: get_tooltip("deleteRecord"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "addNewRecord",
                            label: "AddNewRecord",
                            tooltip: get_tooltip("addNewRecord"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "exportToExcel",
                            label: "ExportToExcel",
                            tooltip: get_tooltip("exportToExcel"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "useSQLiteCache",
                            label: "UseSQLiteCache",
                            tooltip: get_tooltip("useSQLiteCache"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "pageSize",
                            label: "PageSize",
                            tooltip: get_tooltip("pageSize"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "displayToolbar",
                            label: "DisplayToolbar",
                            tooltip: get_tooltip("displayToolbar"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showFilterRow",
                            label: "ShowFilterRow",
                            tooltip: get_tooltip("showFilterRow"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showFilterOperationChooser",
                            label: "ShowFilterOperationChooser",
                            tooltip: get_tooltip("showFilterOperationChooser"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showGroupPanel",
                            label: "ShowGroupPanel",
                            tooltip: get_tooltip("showGroupPanel"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showCommandButtons",
                            label: "ShowCommandButtons",
                            tooltip: get_tooltip("showCommandButtons"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onGridAction",
                            label: "OnGridAction",
                            tooltip: get_tooltip("onGridAction"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterRender",
                            label: "OnAfterRender",
                            tooltip: get_tooltip("onAfterRender"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onSelectionChanged",
                            label: "OnSelectionChanged",
                            tooltip: get_tooltip("onSelectionChanged"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAddNew",
                            label: "OnAddNew",
                            tooltip: get_tooltip("onAddNew"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Grid Field',
            group: 'basic',
            icon: 'fa fa-th',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfGridField.schema()
        };
    }


    render(children) {
        var wrapper = $("<div></div>");

        var container = $("<div></div>");
        container.empty();
        var table = $('<table></table>');

        var headerRow = $('<tr></tr>');
        headerRow.append('<th>Column</th>');
        headerRow.append('<th>Column</th>');
        headerRow.append('<th>Column</th>');
        headerRow.append('<th>Column</th>');
        headerRow.append('<th>Column</th>');
        table.append(headerRow);

        var row1 = $('<tr></tr>');
        row1.append('<td>&nbsp</td>');
        row1.append('<td>&nbsp</td>');
        row1.append('<td>&nbsp</td>');
        row1.append('<td>&nbsp</td>');
        row1.append('<td>&nbsp</td>');
        table.append(row1);

        var row2 = $('<tr></tr>');
        row2.append('<td>&nbsp</td>');
        row2.append('<td>&nbsp</td>');
        row2.append('<td>&nbsp</td>');
        row2.append('<td>&nbsp</td>');
        row2.append('<td>&nbsp</td>');
        table.append(row2);

        container.append(table);
        container.find("table").css("width", "100%");
        container.find("th, td").css("border", "1px solid silver");
        container.find("th").css("background-color", "#F4F4F4")

        wrapper.append(container);

        return super.render(wrapper.html());
    }

}

class epfImageField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();
    }

    static customProps() {
        return {
            type: "epfImageField",
            name: "",
            label: "Image Field",
            url: "",
            visible: true,
            visibleFormula: "",
            height: 50,
            uploadImage: false,
            enableZoom: false,
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onChange: "",
            onClick: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "url",
                            label: "ImageUrl",
                            tooltip: get_tooltip("url"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "height",
                            label: "Height",
                            tooltip: get_tooltip("height"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "uploadImage",
                            label: "UploadImage",
                            tooltip: get_tooltip("uploadImage"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "enableZoom",
                            label: "EnableZoom",
                            tooltip: get_tooltip("enableZoom"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        }
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onClick",
                            label: "OnClick",
                            tooltip: get_tooltip("onClick"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Image Field',
            group: 'basic',
            icon: 'fa fa-image',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfImageField.schema()
        };
    }

    render(children) {
        var url = "images/framework/DDM/default-image.jpg";
        if (this.component.url) {
            url = this.component.url;
        }
        var template = '<input type="image" style="display: block;margin-left: auto;margin-right: auto; object-fit: scale-down; width:100%; height:' + this.component.height + 'px" src="' + url + '">';
        return super.render(template);
    }

}

class epfChatBoxField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }

    }

    static customProps() {
        return {
            type: "epfChatBoxField",
            name: "",
            label: "ChatBox",
            fieldAttr: [
                "Add",
                "Update"
            ],
            visible: true,
            visibleFormula: "",
            height: 300,
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onSend: "",
            OnMessageChanged: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "height",
                            label: "Height",
                            tooltip: get_tooltip("height"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onSend",
                            label: "OnSend",
                            tooltip: get_tooltip("onSend"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "OnMessageChanged",
                            label: "OnMessageChanged",
                            tooltip: get_tooltip("OnMessageChanged"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'ChatBox',
            group: 'basic',
            icon: 'fa fa-comments',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfChatBoxField.schema()
        };
    }

    render(children) {

        var height = this.component.height;
        if (height < 300) height = 300;

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("text-align", "center")
            .css("display", "flex")
            .css("height", height);

        var input = $('<span>')
            .addClass("fa fa-comments")
            .css("margin", "auto")
            .css("display", "block")
            .css("color", "silver")
            .css("font-size", "80px");

        container.append(input);
        wrapper.append(container);
        return super.render(wrapper.html());
    }

}

/*
    Dashboard (9-Dec-2026): charts counted from a database view - the program's picks, or a design made in the Design window
    (lib/viewdashboard, ViewDashboard.design). Settings made like ChatBox's. The design is kept with the item ("dashboard") and the
    form's Save keeps it (DDM_FORMS_FIELD.dashboard). In the designer the item shows a stand-in, as ChatBox does; the live
    dashboard is on the screen made from the form. The server side is Agent/Dashboard (administrator's session).
*/
class epfDashboardField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfDashboardField",
            name: "",
            label: "Dashboard",
            fieldAttr: [
                "Add",
                "Update"
            ],
            viewFrom: "typed",
            view: "",
            dashboard: null,
            designedOn: "",
            useProgramPicks: true,
            slider: false,
            sliderColumns: [],
            sliderStartsOn: "",
            visible: true,
            visibleFormula: "",
            clickToFilter: true,
            height: 300,
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onAfterRender: "",
            onFilterChanged: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    static editForm = function () {
        var trueFalse = { values: [{ label: "True", value: true }, { label: "False", value: false }] };
        return {
            components: [{
                type: "tabs",
                key: "tabs",
                components: [{
                    label: "Properties",
                    key: "properties",
                    weight: 0,
                    components: [{
                        type: 'fieldset',
                        key: 'data',
                        legend: 'Data',
                        components: [
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "name",
                                label: "Name",
                                tooltip: get_tooltip("name"),
                                labelPosition: "left-right",
                                validate: {
                                    custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                                }
                            },
                            {
                                type: "hidden",
                                customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "label",
                                label: "Label",
                                tooltip: get_tooltip("label"),
                                labelPosition: "left-right"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "fieldAttr",
                                label: "EnableModes",
                                tooltip: get_tooltip("fieldAttr"),
                                labelPosition: "left-right",
                                widget: "choicesjs",
                                multiple: true,
                                data: {
                                    values: [
                                        { label: "NeutralMode", value: "Neutral" },
                                        { label: "AddMode", value: "Add" },
                                        { label: "UpdateMode", value: "Update" },
                                        { label: "DeleteMode", value: "Delete" },
                                        { label: "EnquiryMode", value: "Enquiry" },
                                        { label: "PrintMode", value: "PrintMode" },
                                        { label: "QueryMode", value: "Query" }
                                    ]
                                }
                            },
                            {
                                // Ad Hoc (10-Dec-2026): the view typed below, or the Ad Hoc query open on the screen
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "viewFrom",
                                label: "ViewFrom",
                                // 18-Dec-2026: "A view I pick" became "Select dashboard view" (the user's name): the View box below starts on
                                // this form's own view (its Base View) and a view picked there stays as picked. The value stays "typed".
                                tooltip: "Where the dashboard's view comes from. Select dashboard view: this form's own view, or another one you pick with the list button. The query open on the screen: for Ad Hoc Query (NEW) - the dashboard shows whichever query is opened, with the program's picks.",
                                labelPosition: "left-right",
                                widget: "html5",
                                data: { values: [{ label: "Select dashboard view", value: "typed" }, { label: "The query open on the screen", value: "query" }] }
                            },
                            {
                                type: "htmlelement",
                                key: "fromQueryNote",
                                tag: "p",
                                input: false,
                                content: "Each time someone opens a query and presses Execute, the dashboard shows that query's view, counted with its filter boxes. A newly published view works straight away. Nothing else to set here: the program picks the charts for each query.",
                                customConditional: "show = data.viewFrom === 'query';"
                            },
                            {
                                // 14-Dec-2026 (the boss's ask; was a dropdown since 10-Dec): a box with a pick list - the list button, or
                                // typing in the box, opens "Pick List - View", searched by the view's name or description; the views
                                // published from the View Builder for your company first. The value is still the view's name, so forms
                                // saved before keep theirs. 18-Dec-2026: empty = this form's own view (its Base View): the box shows it,
                                // and the dashboard follows the form when its Base View changes.
                                input: true,
                                tableView: true,
                                type: "epfDashViewPick",
                                key: "view",
                                label: "View",
                                tooltip: "The database view the dashboard counts: this form's own view, unless you pick another one with the list button (or type in the box): search by the view's name or by words from its description. The views published from the View Builder for your company come first.",
                                labelPosition: "left-right",
                                placeholder: "Pick a view (click the list button)",
                                clearOnHide: false,
                                customConditional: "show = data.viewFrom !== 'query';",
                                validate: {
                                    custom: 'valid = data.viewFrom === "query" ? true : (epfDashboardViewError(input, instance) || true);'
                                }
                            }
                        ]
                    }, {
                        type: 'fieldset',
                        key: 'dashboardSet',
                        legend: 'Dashboard',
                        components: [
                            {
                                type: "button",
                                key: "designDashboard",
                                label: "Design",
                                action: "custom",
                                custom: "epfDashboardDesign(instance, data);",
                                theme: "primary",
                                size: "sm",
                                input: false,
                                tableView: false,
                                customConditional: "show = data.viewFrom !== 'query';",
                                tooltip: "Opens the design window: change chart types, move, resize, add or remove charts. Done keeps the design with this item; the form's Save keeps it with the form."
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "designStatus",
                                label: "DesignStatus",
                                tooltip: "What the form shows: the program's picks (made from the view each time the form opens), or your design.",
                                labelPosition: "left-right",
                                disabled: true,
                                persistent: false,
                                // a design counts only on the view it was made for (18-Dec-2026: a following item's form view may change)
                                calculateValue: "var n = data.dashboard && data.dashboard.rows ? data.dashboard.rows.reduce(function (s, r) { return s + r.length; }, 0) : 0; " +
                                                "value = data.viewFrom === 'query' ? 'Follows the query open on the screen (the program picks its charts)' : " +
                                                "epfDashDesignFits(data) ? 'Designed on ' + (data.designedOn || '') + ' (' + n + ' charts)' : 'The program\\'s picks, made from the view each time the form opens';"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "useProgramPicks",
                                label: "UseProgramPicks",
                                tooltip: "True: the program picks the charts from the view each time the form opens. False: the form shows your design (a design is kept either way).",
                                labelPosition: "left-right",
                                widget: "html5",
                                clearOnHide: false,
                                customConditional: "show = data.viewFrom !== 'query';",
                                data: trueFalse
                            },
                            {
                                // the slider (17-Dec-2026, the approved prototype 12Pko7237YhNqh1fVbDZpZ): a range slider over the whole
                                // dashboard for the people using the form; off unless set (forms saved before have none)
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "slider",
                                label: "Slider",
                                tooltip: "True: the people using the form get a slider above the charts to narrow the whole dashboard by a date or a number. False: no slider.",
                                labelPosition: "left-right",
                                widget: "html5",
                                data: trueFalse
                            },
                            {
                                input: true,
                                tableView: false,
                                type: "epfDashSliderCols",
                                key: "sliderColumns",
                                label: "SliderColumns",
                                tooltip: "The columns the people using the form can switch the slider to: dates and numbers of the view. Empty: the program picks.",
                                labelPosition: "left-right",
                                clearOnHide: false,
                                customConditional: "show = data.viewFrom !== 'query' && data.slider === true;"
                            },
                            {
                                input: true,
                                tableView: false,
                                type: "epfDashSliderStart",
                                key: "sliderStartsOn",
                                label: "SliderStartsOn",
                                tooltip: "Which of the columns the slider shows when the form opens.",
                                labelPosition: "left-right",
                                clearOnHide: false,
                                customConditional: "show = data.viewFrom !== 'query' && data.slider === true;"
                            },
                            {
                                type: "htmlelement",
                                key: "sliderQueryNote",
                                tag: "p",
                                input: false,
                                content: "The program picks the slider's columns for each query: dates and numbers that most records have.",
                                customConditional: "show = data.viewFrom === 'query' && data.slider === true;"
                            },
                            {
                                type: "htmlelement",
                                key: "sliderOffNote",
                                tag: "p",
                                input: false,
                                content: "No slider: the dashboard shows as it does today.",
                                customConditional: "show = data.slider !== true;"
                            },
                            { type: "hidden", key: "dashboard", input: true },
                            { type: "hidden", key: "designedOn", input: true }
                        ]
                    }, {
                        type: 'fieldset',
                        key: 'appearence',
                        legend: 'Appearence',
                        components: [
                            {
                                input: true,
                                tableView: true,
                                type: "number",
                                key: "height",
                                label: "Height",
                                tooltip: get_tooltip("height"),
                                labelPosition: "left-right"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "boostrapControlWidth",
                                label: "BoostrapControlWidth",
                                tooltip: get_tooltip("boostrapControlWidth"),
                                labelPosition: "left-right"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "boostrapCssClass",
                                label: "BoostrapCssClass",
                                tooltip: get_tooltip("boostrapCssClass"),
                                labelPosition: "left-right"
                            }
                        ]
                    }, {
                        type: 'fieldset',
                        key: 'display',
                        legend: 'Display',
                        components: [
                            {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "visible",
                                label: "Visible",
                                tooltip: get_tooltip("visible"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: trueFalse
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "visibleFormula",
                                label: "VisibleFormula",
                                tooltip: get_tooltip("visibleFormula"),
                                labelPosition: "left-right"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "clickToFilter",
                                label: "ClickToFilter",
                                tooltip: "True: people can click a bar to filter the whole dashboard. False: view only.",
                                labelPosition: "left-right",
                                widget: "html5",
                                data: trueFalse
                            }
                        ]
                    }]
                }, {
                    key: "eventsTab",
                    label: "Events",
                    weight: 1,
                    components: [{
                        type: 'fieldset',
                        key: 'events',
                        legend: 'Events',
                        components: [
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "onAfterRender",
                                label: "OnAfterRender",
                                tooltip: "Runs after the dashboard is drawn.",
                                labelPosition: "left-right"
                            },
                            {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "onFilterChanged",
                                label: "OnFilterChanged",
                                tooltip: "Runs when someone clicks a bar to filter the dashboard, clears a filter, or moves the slider.",
                                labelPosition: "left-right"
                            }
                        ]
                    }]
                }]
            }]
        };
    };

    static builderInfo() {
        return {
            title: 'Dashboard',
            group: 'basic',
            icon: 'fa fa-pie-chart',
            weight: 71,
            schema: epfDashboardField.schema()
        };
    }

    // the stand-in in the designer, like ChatBox's: an icon, and which view it counts (18-Dec-2026: an empty View is this form's view)
    render(children) {
        if (_epfDashStandIns.indexOf(this) < 0) _epfDashStandIns.push(this);     // redrawn when this form's Base View changes
        var height = this.component.height;
        if (height < 300) height = 300;
        var own = String(this.component.view || "").trim();
        var fromQuery = this.component.viewFrom === "query";
        var form = own || fromQuery ? "" : epfDashFormView();
        var designed = epfDashDesignFits(this.component);
        var capText;
        if (fromQuery) capText = "Follows the query open on the screen";
        else if (form) {
            // the form's view is checked by the server: until the answer comes, the caption does not say it can't be used
            var hit = epfDashCheck(form), self = this;
            if (hit.refused) capText = "This form's view can't be used · " + form;
            else capText = "This form's view · " + form + (designed ? " · designed" : "");
            if (!hit.done && !this._epfRedrawOnCheck) {
                this._epfRedrawOnCheck = true;
                hit.promise.then(function (h) {
                    self._epfRedrawOnCheck = false;
                    if (h.refused && self.element && document.body.contains(self.element)) { try { self.redraw(); } catch (e) { } }
                });
            }
        }
        else capText = own ? "View " + own + (designed ? " · designed" : "") : "No view yet";

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("text-align", "center")
            .css("display", "flex")
            .css("flex-direction", "column")
            .css("justify-content", "center")
            .css("height", height);
        var icon = $('<span>')
            .addClass("fa fa-pie-chart")
            .css("margin", "0 auto")
            .css("display", "block")
            .css("color", "silver")
            .css("font-size", "80px");
        var caption = $('<div>')
            .css("margin-top", "10px")
            .css("color", "silver")
            .css("font-size", "14px")
            .text(capText);

        container.append(icon);
        container.append(caption);
        wrapper.append(container);
        return super.render(wrapper.html());
    }
}

// ---------- the Dashboard item's helpers: the server (through the session), the View box's check, the Design window ----------
function epfDashboardFetch(req) {
    if (!window._sessionInstance) return Promise.reject(new Error("no session"));
    return window._sessionInstance.invokeMethodAsync("PostJsonStringAsync", "Agent/Dashboard", JSON.stringify(req)).then(function (s) {
        return s ? JSON.parse(s) : { ok: false, error: "No answer from the server." };
    });
}

// The View list (10-Dec-2026; descriptions for the pick list 14-Dec-2026): asked from the server once per page (about 4,800 views) -
// the views published for your company first (title + description), then the View Builder's list (caption + purpose line, if any).
// -> { items: [{ n: name, d: description, sub: second line, pub }] }, or { items: [], error } and asked again the next time.
var _epfDashViewList = null;
function epfDashboardViewList() {
    if (!_epfDashViewList) {
        var item = function (n, d, sub, pub) {
            n = String(n || ""); d = String(d || ""); sub = String(sub || "");
            return { n: n, d: d, sub: sub, pub: pub, hn: n.toLowerCase(), hd: d.toLowerCase(), hs: sub.toLowerCase() };
        };
        _epfDashViewList = epfDashboardFetch({ listViews: true }).then(function (r) {
            if (!r || !r.ok) throw new Error((r && r.error) || "No answer from the server.");
            var items = [];
            (r.published || []).forEach(function (p) { items.push(item(p.name, p.title || p.name, p.desc, true)); });
            (r.list || []).forEach(function (l) { items.push(item(l[0], l[1], l[2], false)); });
            return { items: items };
        }).catch(function (e) {
            _epfDashViewList = null;
            var msg = (e && e.message) || String(e);
            console.warn("Dashboard: the list of views could not be read. " + msg);
            return { items: [], error: "The list of views could not be read: " + msg };
        });
    }
    return _epfDashViewList;
}

function epfDashEsc(s) {
    return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) { return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]; });
}

// Search: every word typed must be in the view's name or its description, in any order ("_" splits words, so "leave balance" finds
// SV_RPT_LEAVE_BALANCE and "Leave Employee Record Balance"; the grid's own search would look for the whole text only).
function epfDashboardViewMatch(v, text) {
    var words = String(text || "").toLowerCase().split(/[\s_,]+/).filter(Boolean);
    if (!words.length) return true;
    var hay = v.hn + " " + v.hd;
    return words.every(function (w) { return hay.indexOf(w) >= 0; });
}

// "Pick List" (14-Dec-2026; made like MecWise's own the same afternoon, the user's ask): the popup of a MecWise pick list field -
// Bootstrap modal-lg with the theme's purple "dialog-title" bar, MecWise's grid (DevExtreme dxDataGrid with DXHelper's
// _render_dxDataGrid options and a pick list's paging 10 / All, single selection, Excel export) and a Close button - plus, at the
// boss's ask, the grid's own search box (name or description). One click on a row picks it, as in MecWise. Drawn here because the
// real one belongs to a screen field and this is the Form Builder's settings window (z-index 10000).
// current = the view in the box (its page is shown, its row marked); text = what was typed in the box (starts the search).
// Resolves the picked view's name, or null (Close, ×, Escape, a click outside).
function epfDashboardPickList(current, text) {
    return new Promise(function (resolve) {
        var back = document.activeElement, grid = null, done = false;
        var cur = String(current || "").trim().toUpperCase();
        var wrap = document.createElement("div");
        wrap.className = "epf-pl-wrap";
        wrap.innerHTML =
            '<div class="modal show epf-pl-modal" role="dialog" aria-modal="true" aria-label="Pick List" tabindex="-1">' +
            '<div class="modal-dialog modal-lg"><div class="modal-content">' +
            '<div class="modal-header dialog-title"><h6 class="modal-title">Pick List</h6>' +
            '<button type="button" class="close" data-pl="x" aria-label="Close">&times;</button></div>' +
            '<div class="modal-body"><div class="border rounded top-buffer-small p-0 field-grid-view-container"><div class="container-fluid"><div class="row">' +
            '<div class="field-grid-view" data-pl="grid" style="width:100%"></div></div></div></div><p class="epf-pl-msg" data-pl="msg">Loading...</p></div>' +
            '<div class="modal-footer"><button type="button" class="btn btn-default" data-pl="close">Close</button></div>' +
            '</div></div></div><div class="modal-backdrop show epf-pl-backdrop"></div>';
        document.body.appendChild(wrap);
        var modal = wrap.querySelector(".epf-pl-modal");
        var el = function (k) { return wrap.querySelector('[data-pl="' + k + '"]'); };

        function close(name) {
            if (done) return;
            done = true;
            document.removeEventListener("keydown", onKey, true);
            var g = grid; grid = null;
            wrap.remove();
            if (g) setTimeout(function () { try { g.dispose(); } catch (e) { } }, 0);
            if (back && back.focus) back.focus();
            resolve(name || null);
        }
        // Escape closes the pick list only (not the settings window under it), as Bootstrap's modal does
        function onKey(e) {
            if (e.key === "Escape" && document.body.contains(wrap)) { e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation(); close(null); }
        }
        document.addEventListener("keydown", onKey, true);
        el("x").addEventListener("click", function () { close(null); });
        el("close").addEventListener("click", function () { close(null); });
        modal.addEventListener("mousedown", function (e) { if (e.target === modal) close(null); });   // a click outside the popup
        modal.focus();

        epfDashboardViewList().then(function (r) {
            if (done) return;
            if (r.error) { el("msg").textContent = r.error; return; }
            if (!window.DevExpress || !DevExpress.ui || !DevExpress.ui.dxDataGrid) { el("msg").textContent = "The pick list's grid is not loaded on this page yet. Close this and try again."; return; }
            el("msg").style.display = "none";
            var rows = r.items.map(function (v, i) { return { VIEW_NAME: v.n, DESCRIPTION: v.d, FROM: v.pub ? "Published" : "View list", _v: v, _i: i }; });
            // the search box holding a view's exact name puts that view at the top; the rest keep the list's order
            var exactFirst = function (row) {
                var s = String((grid ? grid.option("searchPanel.text") : text) || "").trim().toUpperCase();
                return (s && String(row.VIEW_NAME).toUpperCase() === s ? 0 : 1) * 1e7 + row._i;
            };
            grid = new DevExpress.ui.dxDataGrid(el("grid"), {
                dataSource: rows,
                keyExpr: "VIEW_NAME",
                columns: [
                    {
                        dataField: "VIEW_NAME", caption: "View Name", width: 270,
                        calculateFilterExpression: function (value, op, target) {
                            if (target === "search") return [function (row) { return epfDashboardViewMatch(row._v, value); }, "=", true];
                            return this.defaultCalculateFilterExpression.apply(this, arguments);
                        }
                    },
                    { dataField: "DESCRIPTION", caption: "Description" },
                    { dataField: "FROM", caption: "From", width: 100 },
                    {
                        name: "epfOrder", visible: false, showInColumnChooser: false, allowSearch: false, allowFiltering: false,
                        allowGrouping: false, allowExporting: false, sortOrder: "asc",
                        calculateCellValue: function (row) { return row._i; }, calculateSortValue: exactFirst
                    }
                ],
                // as DXHelper's _render_dxDataGrid (every MecWise grid) ...
                hoverStateEnabled: true,
                allowColumnResizing: true,
                columnResizingMode: "nextColumn",
                columnMinWidth: 50,
                showColumnLines: true,
                showRowLines: true,
                rowAlternationEnabled: true,
                showBorders: true,
                allowColumnReordering: true,
                noDataText: "",
                filterRow: { visible: true, applyFilter: "auto" },
                groupPanel: { visible: true },
                grouping: { autoExpandAll: false },
                export: { enabled: true },
                onExporting: function (e) {
                    var workbook = new ExcelJS.Workbook(), worksheet = workbook.addWorksheet("Sheet");
                    DevExpress.excelExporter.exportDataGrid({ component: e.component, worksheet: worksheet, autoFilterEnabled: true }).then(function () {
                        workbook.xlsx.writeBuffer().then(function (buffer) { saveAs(new Blob([buffer], { type: "application/octet-stream" }), "DataGrid.xlsx"); });
                    });
                },
                // ... and a pick list's: 10 rows a page or All, one row picked
                paging: { pageSize: 10 },
                pager: { visible: true, showPageSizeSelector: true, allowedPageSizes: [10, "all"], showNavigationButtons: true },
                selection: { mode: "single" },
                // the boss's ask: one box that searches the name and the description
                searchPanel: { visible: true, width: 240, placeholder: "Search...", text: String(text || "") },
                onRowPrepared: function (e) {
                    if (e.rowType !== "data" || !cur || String(e.key).toUpperCase() !== cur) return;
                    var re = e.rowElement;   // a plain element, or wrapped by jQuery when the page has it
                    re = re && (re.classList ? re : (re.get ? re.get(0) : re[0]));
                    if (re) re.classList.add("epf-pl-current");
                },
                onSelectionChanged: function (e) {
                    var row = e.selectedRowsData && e.selectedRowsData[0];
                    if (row) close(row.VIEW_NAME);
                },
                onContentReady: function (e) {
                    if (e.component._epfShown) return;
                    e.component._epfShown = true;
                    // reopened with a view in the box and nothing typed: on that view's page; the cursor in the search box
                    var hit = !text && cur ? rows.filter(function (x) { return x.VIEW_NAME.toUpperCase() === cur; })[0] : null;
                    if (hit) e.component.navigateToRow(hit.VIEW_NAME);
                    var s = wrap.querySelector(".dx-datagrid-search-panel input");
                    if (s) { s.focus(); var n = s.value.length; try { s.setSelectionRange(n, n); } catch (x) { } }
                }
            });
        });
    });
}

// ---------- this form's own view (18-Dec-2026, the approved prototype For6EgVLLPei3knYEFVcVe) ----------
// A Dashboard whose View is empty counts this form's own view: the Base View on the Form Builder's Data page. That page keeps it in
// a DevExpress text box ("..._BASE_VIEW", on the page in the Designer view too), found from the builder's own element upwards so
// another screen's box is never read. No box (the builder used elsewhere): no form view, and an empty View is "No view yet" as before.
// 18-Dec-2026 (acceptance test): the builder draws its items BEFORE render_formio_form's "await Formio.builder(...)" answers, so on
// that first drawing _formioBuilder is not set yet (or is an earlier form's, no longer on the page) and a saved Dashboard that uses
// this form's view said "No view yet" until something drew it again. Then: the page's Base View box, when the page has exactly one.
function epfDashFormViewBox() {
    var sel = '[id$="__BASE_VIEW"][field-type="dxTextBox"]';
    var b = typeof _formioBuilder !== "undefined" ? _formioBuilder : null, box = null;
    if (b && b.element && document.body.contains(b.element)) {
        for (var p = b.element; p && p !== document.documentElement && !box; p = p.parentElement) box = p.querySelector(sel);
    } else {
        var all = document.querySelectorAll(sel);
        if (all.length === 1) box = all[0];
    }
    if (!box || !window.DevExpress || !DevExpress.ui || !DevExpress.ui.dxTextBox) return null;
    try { return DevExpress.ui.dxTextBox.getInstance(box) || null; } catch (e) { return null; }
}
function epfDashFormView() {
    var box = epfDashFormViewBox();
    if (!box) return "";
    epfDashWatchFormView(box);
    return String(box.option("value") || "").trim();
}

// When someone changes the form's Base View (typing in it, not the page loading another form), the dashboards that use the form's
// view follow it: a short message says so (on a form that has a Dashboard), and their stand-ins show the new view. A design made for
// the old view stays with the item but no longer fits: the form shows the program's picks until it is designed again.
var _epfDashWatched = null;
function epfDashWatchFormView(box) {
    if (!box || box === _epfDashWatched) return;
    _epfDashWatched = box;
    var last = String(box.option("value") || "").trim().toUpperCase();
    box.on("valueChanged", function (e) {
        var now = String(e.value || "").trim().toUpperCase(), old = last;
        last = now;
        if (now === old) return;
        if (e.event) epfDashFormViewChanged(old, now);
        else epfDashRedrawStandIns();       // filled by the page itself (a form loading): the stand-ins show it, no message
    });
}
// 18-Dec-2026 (acceptance test): every Dashboard stand-in drawn on the page (render() lists itself), not the ones _formioBuilder holds:
// when another form's builder was open in the same page, the page fills this form's Base View box while _formioBuilder may still be
// the other form's, and this form's stand-in kept the other form's view.
var _epfDashStandIns = [];
function epfDashRedrawStandIns() {
    _epfDashStandIns = _epfDashStandIns.filter(function (c) { return c.element && document.body.contains(c.element); });
    _epfDashStandIns.slice().forEach(function (c) { try { c.redraw(); } catch (x) { } });
}
function epfDashFormViewChanged(old, now) {
    var b = typeof _formioBuilder !== "undefined" ? _formioBuilder : null;
    if (!b || !b.form) return;
    var all = [];
    Formio.Utils.eachComponent(b.form.components || [], function (c) { if (c.type === "epfDashboardField") all.push(c); }, true);
    if (!all.length) return;
    var redraw = epfDashRedrawStandIns;
    redraw();
    if (!now) return;
    var follow = all.filter(function (c) { return c.viewFrom !== "query" && !String(c.view || "").trim(); });
    var lost = follow.filter(function (c) { return c.useProgramPicks === false && c.dashboard && String(c.dashboard.view || "").toUpperCase() === old; })
                     .map(function (c) { return c.name || c.key; });
    epfDashCheck(now).promise.then(function (h) {
        var msg = "This form's view is now " + now + ". " +
            (follow.length === 1 ? "1 dashboard uses this form's view and follows it" : follow.length ? follow.length + " dashboards use this form's view and follow it" : "A new Dashboard will start on it") +
            (h.refused ? ", but it can't be used: " + epfDashWhy(now, h.error) : ".") +
            (lost.length ? " " + lost.join(", ") + " had a design for " + old + ": it shows the program's picks until it is designed again." : "");
        if (window.DevExpress && DevExpress.ui && DevExpress.ui.notify) DevExpress.ui.notify(msg, h.refused ? "warning" : "info", 8000);
        if (h.refused) redraw();
    });
}

// The server's check of a view (allowed, company column, how many rows), asked once per view while a settings window is open:
// { done, ok, refused, error, rows, promise }. Only the server's safety check saying no is "refused" (this form's view can't be
// used). No answer, a slow count or a failed ask is answered but not known: nothing is held against this form's view, and it is
// not asked again straight away (that could ask without end) - views refused or not known are asked again when a settings window
// opens (epfDashForgetChecks: a form saved since, a database that was slow).
var _epfDashChecks = {};
function epfDashCheck(view) {
    var v = String(view || "").trim().toUpperCase();
    var hit = _epfDashChecks[v];
    if (!hit) {
        hit = _epfDashChecks[v] = { done: false };
        hit.promise = epfDashboardFetch({ view: v, checkOnly: true }).then(function (r) {
            hit.ok = !!(r && r.ok); hit.refused = !!(r && !r.ok && r.refused); hit.error = (r && r.error) || ""; hit.rows = r && r.rowsAll;
            hit.done = true;
            return hit;
        }, function () { hit.ok = false; hit.refused = false; hit.error = ""; hit.done = true; return hit; });
    }
    return hit;
}
function epfDashForgetChecks() {
    Object.keys(_epfDashChecks).forEach(function (k) { var h = _epfDashChecks[k]; if (h.done && !h.ok) delete _epfDashChecks[k]; });
}

// the server's reason, said about "it" (this form's view): "SV_X has no company column ... It is not offered." -> "it has no company
// column ..." (the same words as the screen's message, DashboardShow.Why)
function epfDashWhy(view, err) {
    var r = String(err || "").replace(/\s*It is not offered\.?$/, "").replace(/, so it is not offered for dashboards\.?$/, ".");
    var v = String(view || "");
    if (r.toUpperCase().indexOf(v.toUpperCase() + " ") === 0) r = "it " + r.slice(v.length + 1);
    else if (r.toUpperCase().indexOf(v.toUpperCase() + "'S ") === 0) r = "its " + r.slice(v.length + 3);
    else if (/^There is no view called/.test(r)) r = "there is no view with that name in the database.";
    return r;
}

// the item's view: the one picked in the View box, else this form's own view
function epfDashItemView(data) {
    return String((data && data.view) || "").trim() || epfDashFormView();
}

// a design counts only on the view it was made for (18-Dec-2026: an item that follows the form may be on another view now)
function epfDashDesignFits(data) {
    if (!data || data.useProgramPicks !== false || !data.dashboard) return false;
    var made = String(data.dashboard.view || "").trim().toUpperCase();
    return !made || made === epfDashItemView(data).toUpperCase();
}

// a design made for another view does not fit this one: back to the program's picks. 18-Dec-2026: on every check of the box, not only
// on a view's first one (a view checked before - in another item's settings - kept the other view's design).
function epfDashFitDesign(instance, v) {
    var root = instance && instance.root, d = root && root.data;
    if (!d || !d.dashboard || String(d.dashboard.view || "").toUpperCase() === v || root._epfFitting) return;
    root._epfFitting = true;
    setTimeout(function () {
        root._epfFitting = false;
        var dd = root.data;
        if (!dd || !dd.dashboard || String(dd.dashboard.view || "").toUpperCase() === v || epfDashItemView(dd).toUpperCase() !== v) return;
        epfDashboardSet(root, "dashboard", null); epfDashboardSet(root, "designedOn", ""); epfDashboardSet(root, "useProgramPicks", true);
        if (root.triggerChange) root.triggerChange();
    }, 0);
}

// The View box's red message: the server's answer for the box's view. An empty box is this form's view: when that can't be used,
// the message says why, and the box shows it before anything is touched (Form.io keeps an untouched box's message hidden).
function epfDashboardViewError(input, instance) {
    var own = String(input || "").trim(), v = (own || epfDashFormView()).toUpperCase();
    if (!v) return "";
    var hit = epfDashCheck(v);
    if (!hit.done) {
        if (instance && instance._epfWaitingFor !== v) {
            instance._epfWaitingFor = v;
            hit.promise.then(function () {
                if (instance._epfWaitingFor === v) instance._epfWaitingFor = null;
                if (instance.paintState) instance.paintState();
                if (instance.triggerChange) instance.triggerChange();
            });
        }
        return "";
    }
    if (own && !hit.ok) return hit.error;                 // a picked view: the server's words, as before
    if (hit.refused) {
        if (instance && instance.pristine && instance.setPristine) instance.setPristine(false);
        return "This form's view can't be used: " + epfDashWhy(v, hit.error) + " Pick another view with the list button.";
    }
    if (hit.ok) epfDashFitDesign(instance, v);
    return "";
}

// a setting of the item from code: through its box when it has one (setting the data first would leave a dropdown showing the
// old choice - the box sees no change)
function epfDashboardSet(root, key, value) {
    var c = root.getComponent(key);
    if (c) c.setValue(value);
    root.data[key] = value;
}

// the Design window's script and look (lib/viewdashboard), loaded the first time it is needed
var _epfDashLoading = null;
function epfLoadViewDashboard() {
    if (window.ViewDashboard) return Promise.resolve();
    if (_epfDashLoading) return _epfDashLoading;
    _epfDashLoading = new Promise(function (resolve, reject) {
        var css = document.createElement("link");
        css.rel = "stylesheet"; css.href = "lib/viewdashboard/viewdashboard.css?v=20261217a";
        document.head.appendChild(css);
        var js = document.createElement("script");
        js.src = "lib/viewdashboard/viewdashboard.js?v=20261217a";
        js.onload = function () { resolve(); };
        js.onerror = function () { _epfDashLoading = null; reject(new Error("lib/viewdashboard/viewdashboard.js could not be loaded")); };
        document.head.appendChild(js);
    });
    return _epfDashLoading;
}

// the Design button: the design window over the whole screen; Done keeps the design in this item's settings (the settings window's
// Save keeps it with the item, the form's Save with the form)
async function epfDashboardDesign(button, data) {
    var root = button.root, viewComp = root.getComponent("view");
    if (data.viewFrom === "query") return;                // follows the query on the screen: nothing to design (the button is hidden)
    var view = epfDashItemView(data);                     // the picked view, else this form's own view
    if (!view) { if (viewComp) viewComp.setCustomValidity("Pick the view first.", true); return; }
    if (epfDashboardViewError(data.view, viewComp)) return;
    try { await epfLoadViewDashboard(); }
    catch (e) { if (viewComp) viewComp.setCustomValidity("The design window could not be loaded: " + e.message, true); return; }
    var keep = epfDashDesignFits(data) && !!data.dashboard.view;
    var card = await ViewDashboard.design({ view: view, dashboard: keep ? data.dashboard : null, fetch: epfDashboardFetch, label: data.label || data.name });
    if (!card) return;
    epfDashboardSet(root, "dashboard", card);
    epfDashboardSet(root, "designedOn", new Date().toLocaleString("en-SG", { day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" }));
    epfDashboardSet(root, "useProgramPicks", false);
    if (root.triggerChange) root.triggerChange();
}

// The Dashboard settings' View box (14-Dec-2026; made like a MecWise pick list field the same afternoon): a read-only box with the
// grey list button joined to it, showing "NAME (description)" (MecWise's code + description) except while the box has the cursor.
// The button opens the "Pick List"; so do a click in the box and typing or pasting in it (what was typed starts the search); Delete
// or Backspace empties it. The setting itself is Form.io's own input, kept hidden: always the view's name, never the text shown.
// 18-Dec-2026: empty = this form's own view. The box shows it; picking it from the list keeps the box empty (it keeps following the
// form); under a picked view, "Use this form's view (X)" goes back (not when the form's view can't be used: then the list button
// gets a ring, and the red message says why).
class epfDashViewPick extends Formio.Components.components.textfield {
    static schema(...extend) {
        return Formio.Components.components.textfield.schema({ type: "epfDashViewPick", key: "view", label: "View" }, ...extend);
    }

    // a settings window opening: views refused or not known before are asked again
    init() {
        super.init();
        epfDashForgetChecks();
    }

    renderElement(value, index) {
        return '<div class="input-group epf-vpick"><div class="d-none">' + super.renderElement(value, index) + '</div>' +
            '<input type="text" class="form-control field-picklist field-picklist-pickonly" ref="pickShow" readonly autocomplete="off"' +
            ' placeholder="' + epfDashEsc(this.component.placeholder || "") + '" aria-label="View">' +
            '<div class="input-group-append"><button type="button" class="btn btn-outline-secondary field-picklist-button" ref="pickOpen"' +
            ' aria-label="Pick a view from the list" title="Pick a view"><span class="oi oi-list" aria-hidden="true"></span></button></div></div>' +
            '<button type="button" class="btn btn-link epf-vpick-useform" ref="useForm" hidden></button>';
    }

    attach(element) {
        var r = super.attach(element);
        this.loadRefs(element, { pickOpen: "single", pickShow: "single", useForm: "single" });
        if (this.refs.useForm) {
            var me = this;
            this.addEventListener(this.refs.useForm, "click", function (e) { e.preventDefault(); me.pickView(""); });
        }
        var self = this, show = this.refs.pickShow;
        if (show) {
            this.addEventListener(show, "click", function () { self.openPick(""); });
            this.addEventListener(show, "focus", function () { self._focused = true; self.showDesc(); });
            this.addEventListener(show, "blur", function () { self._focused = false; self.showDesc(); });
            this.addEventListener(show, "keydown", function (e) {
                if (e.ctrlKey || e.metaKey || e.altKey) return;              // Ctrl+V comes as a paste, Ctrl+C copies the name
                if (e.key && e.key.length === 1) { e.preventDefault(); self.openPick(e.key); }
                else if (e.key === "Enter" || e.key === "ArrowDown" || e.key === "F4") { e.preventDefault(); self.openPick(""); }
                else if (e.key === "Backspace" || e.key === "Delete") { e.preventDefault(); if (self.dataValue) self.pickView(""); }
            });
            this.addEventListener(show, "paste", function (e) {
                e.preventDefault();
                var t = (e.clipboardData || window.clipboardData).getData("text");
                self.openPick(String(t || "").trim());
            });
        }
        if (this.refs.pickOpen) this.addEventListener(this.refs.pickOpen, "click", function (e) { e.preventDefault(); self.openPick(""); });
        this.showDesc();
        return r;
    }

    setValue(value, flags) {
        var changed = super.setValue(value, flags);
        this.showDesc();
        return changed;
    }

    openPick(text) {
        var self = this;
        if (this._picking || this.disabled) return;
        this._picking = true;
        epfDashboardPickList(this.dataValue || epfDashFormView(), text).then(function (name) {
            self._picking = false;
            if (name && name !== self.dataValue) self.pickView(name);
        });
    }

    // picking this form's own view = "this form's view": the box stays empty, so the dashboard keeps following the form
    pickView(name) {
        var form = epfDashFormView();
        if (name && form && String(name).trim().toUpperCase() === form.toUpperCase()) name = "";
        this.setValue(name, { modified: true });
    }

    // the box's text: the name while it has the cursor, else "NAME (description)" from the list - a view saved before that is not on
    // the list any more says so (its red check message says why). Empty: this form's own view (a new form's view, not on the list
    // yet, shows its name only).
    showDesc() {
        var self = this, box = this.refs && this.refs.pickShow, own = String(this.dataValue || "").trim();
        if (!box) return;
        var v = own || epfDashFormView();
        box.value = v;
        this.paintState();
        if (!v || this._focused) return;
        epfDashboardViewList().then(function (r) {
            var b = self.refs && self.refs.pickShow;
            if (!b || self._focused || epfDashItemView({ view: self.dataValue }) !== v) return;
            var hit = r.items.filter(function (i) { return i.n.toUpperCase() === v.toUpperCase(); })[0];
            b.value = hit ? v + " (" + (hit.d || hit.n) + ")" : r.error || !own ? v : v + " (not on the list of views)";
        });
    }

    // the list button's ring when this form's view can't be used (the pick list is the way on), and the link back to the form's
    // view under a picked view (hidden when there is no form view, or it can't be used)
    paintState() {
        var btn = this.refs && this.refs.pickOpen, link = this.refs && this.refs.useForm;
        if (!btn && !link) return;
        var self = this, own = String(this.dataValue || "").trim(), form = epfDashFormView();
        var hit = form ? epfDashCheck(form) : null, formBad = !!(hit && hit.refused);
        if (hit && !hit.done && !this._epfPaintWait) {
            this._epfPaintWait = true;
            hit.promise.then(function () { self._epfPaintWait = false; self.paintState(); });
        }
        if (btn) btn.classList.toggle("epf-vpick-ready", !own && formBad);
        if (link) {
            link.hidden = !own || !form || formBad;
            link.textContent = "Use this form's view (" + form + ")";
        }
    }
}
Formio.use({ components: { epfDashViewPick: epfDashViewPick } });

// ---------- the slider's settings (17-Dec-2026, the approved prototype 12Pko7237YhNqh1fVbDZpZ) ----------
// The view's date and number columns for "Pick columns", asked once per view (and design) from the server: Agent/Dashboard
// { view, dashboard, sliderList:true } -> { rows, offered:[{ col, caption, kind, has, zeros, pick }], notOffered:[{ col, caption, why }],
// picks:[the program's picks] }, or { error } and asked again the next time.
var _epfSliderLists = {};
function epfDashSliderKey(data) {
    // 18-Dec-2026: an empty View is this form's own view. The columns are read only while the slider's settings show (Slider True,
    // not a query's - the program picks those): reading them copies the view, too slow for every new Dashboard.
    var on = !!data && data.viewFrom !== "query" && data.slider === true;
    var view = on ? epfDashItemView(data).toUpperCase() : "";
    var card = data && data.useProgramPicks === false && data.dashboard && String(data.dashboard.view || "").toUpperCase() === view ? data.dashboard : null;
    return { view: view, card: card, key: view + "|" + (card ? JSON.stringify(card) : "") };
}
function epfDashSliderList(data) {
    var k = epfDashSliderKey(data);
    if (!k.view) return Promise.resolve({ error: "Pick the view first." });
    if (!_epfSliderLists[k.key]) {
        _epfSliderLists[k.key] = epfDashboardFetch({ view: k.view, dashboard: k.card, sliderList: true }).then(function (r) {
            if (!r || !r.ok || !r.slider) throw new Error((r && r.error) || "No answer from the server.");
            return r.slider;
        }).catch(function (e) {
            delete _epfSliderLists[k.key];
            return { error: "The view's columns could not be read: " + ((e && e.message) || e) };
        });
    }
    return _epfSliderLists[k.key];
}
// a column's name as people see it (the View Builder list's caption; the same caption twice: with the column's name)
function epfDashSliderName(list, col) {
    var u = String(col || "").toUpperCase();
    var c = ((list && list.offered) || []).concat((list && list.notOffered) || []).filter(function (x) { return String(x.col).toUpperCase() === u; })[0];
    if (!c) return String(col || "");
    var same = (list.offered || []).filter(function (x) { return x.caption === c.caption; }).length > 1;
    return (c.caption || c.col) + (same ? " (" + c.col + ")" : "");
}
function epfDashNum(n) { return Number(n || 0).toLocaleString("en-SG"); }

// SliderColumns: the picked columns as chips (x removes one) and "Pick columns", a list of the view's date and number columns with how
// many records have a value; none picked = the program picks. The value is a list of column names (at most 8).
class epfDashSliderCols extends FieldComponent {
    static schema(...extend) {
        return FieldComponent.schema({ type: "epfDashSliderCols", key: "sliderColumns", label: "SliderColumns", input: true }, ...extend);
    }
    get defaultSchema() { return epfDashSliderCols.schema(); }
    get emptyValue() { return []; }

    render() {
        return super.render('<div class="epf-scols" ref="scols"><div class="chipsel" data-sc="chips"></div><div class="clist" data-sc="list" hidden></div></div>');
    }

    attach(element) {
        this.loadRefs(element, { scols: "single" });
        var r = super.attach(element), self = this, box = this.refs.scols;
        if (box) {
            this.addEventListener(box, "click", function (e) {
                var rm = e.target.closest("[data-rm]");
                if (rm) { self.setCols(self.cols().filter(function (c) { return c !== rm.dataset.rm; })); return; }
                if (e.target.closest('[data-sc="tg"]')) {
                    self._open = !self._open; self.paint();
                    var f = self._open && box.querySelector('[data-sc="find"]'); if (f) f.focus();
                }
            });
            this.addEventListener(box, "change", function (e) {
                if (e.target.type !== "checkbox") return;
                var c = e.target.value, now = self.cols().filter(function (x) { return x !== c; });
                self.setCols(e.target.checked ? now.concat([c]) : now);
            });
            this.addEventListener(box, "input", function (e) { if (e.target.dataset.sc === "find") { self._find = e.target.value; self.filterList(); } });
        }
        this.load();
        return r;
    }

    getValue() { return this.dataValue; }
    setValue(value, flags) { var changed = super.setValue(value, flags); this.paint(); return changed; }
    cols() { return Array.isArray(this.dataValue) ? this.dataValue.slice() : []; }
    // another view (or design): its columns
    checkData(data, flags, row) {
        if (this.root && epfDashSliderKey(this.root.data).key !== this._key) this.load();
        return super.checkData(data, flags, row);
    }

    load() {
        var self = this, data = this.root ? this.root.data : this.data;
        this._key = epfDashSliderKey(data).key; this._list = null;
        var my = this._seq = (this._seq || 0) + 1;
        this.paint();
        epfDashSliderList(data).then(function (list) { if (my === self._seq) { self._list = list; self.paint(); } });
    }

    setCols(cols) {
        this.updateValue(cols, { modified: true });
        this.paint();
        var start = this.root && this.root.getComponent("sliderStartsOn");
        if (start && start.draw) start.draw();
    }

    paint() {
        var box = this.refs && this.refs.scols;
        if (!box) return;
        var list = this._list, ok = list && !list.error, picked = this.cols(), open = !!this._open;
        var name = function (c) { return ok ? epfDashSliderName(list, c) : c; };
        var offered = ok ? (list.offered || []).map(function (c) { return c.col.toUpperCase(); }) : [];
        box.querySelector('[data-sc="chips"]').innerHTML = (picked.length
            ? picked.map(function (c) {
                var gone = ok && offered.indexOf(c.toUpperCase()) < 0;
                return '<span class="c' + (gone ? " gone" : "") + '"' + (gone ? ' title="Not a date or number column people can use in this view: the slider leaves it out"' : "") + '>' +
                    epfDashEsc(name(c)) + '<button type="button" data-rm="' + epfDashEsc(c) + '" aria-label="Remove ' + epfDashEsc(name(c)) + '">&times;</button></span>';
            }).join("")
            : '<span class="ph">Empty: the program picks</span>') +
            '<button class="tg" type="button" data-sc="tg" aria-expanded="' + open + '">' + (open ? "Close &#9652;" : "Pick columns &#9662;") + '</button>';
        var lst = box.querySelector('[data-sc="list"]');
        lst.hidden = !open;
        if (!open) return;
        if (!list) { lst.innerHTML = '<p class="note">Reading the view\'s columns...</p>'; return; }
        if (list.error) { lst.innerHTML = '<p class="note err">' + epfDashEsc(list.error) + '</p>'; return; }
        var n = list.rows || 0, full = picked.length >= 8, find = lst.querySelector('[data-sc="find"]');
        var opts = (list.offered || []).map(function (c) {
            var on = picked.some(function (p) { return p.toUpperCase() === c.col.toUpperCase(); }), low = c.has - (c.zeros || 0) < n * 0.3;
            return '<label data-find="' + epfDashEsc(((c.caption || "") + " " + c.col).toLowerCase()) + '"><input type="checkbox" value="' + epfDashEsc(c.col) + '"' +
                (on ? " checked" : "") + (full && !on ? " disabled" : "") + '><span>' + epfDashEsc(c.caption || c.col) + '<code>' + epfDashEsc(c.col) + '</code></span>' +
                '<i class="' + (low ? "low" : "") + '">' + (c.kind === "date" ? "date" : "number") + " &middot; " + epfDashNum(c.has) + " of " + epfDashNum(n) + " have one" +
                (c.zeros ? " (" + epfDashNum(c.zeros) + " are 0)" : "") + '</i></label>';
        }).join("");
        // the columns not offered, with why: "Birth Date and Expected Salary (sensitive); Marriage Date (personal)"
        var why = {}, order = [];
        (list.notOffered || []).forEach(function (c) { if (!why[c.why]) { why[c.why] = []; order.push(c.why); } why[c.why].push(c.caption || c.col); });
        var not = order.map(function (w) { var a = why[w]; return (a.length > 1 ? a.slice(0, -1).join(", ") + " and " + a[a.length - 1] : a[0]) + " (" + w + ")"; }).join("; ");
        if (!find) {
            lst.innerHTML = '<input type="search" data-sc="find" placeholder="Find a column..." aria-label="Find a column">' +
                '<div class="copts" data-sc="opts" role="group" aria-label="Date and number columns of the view"></div><p class="note" data-sc="most" hidden>8 columns is the most.</p>' +
                '<p class="notoff" data-sc="not"></p>';
            find = lst.querySelector('[data-sc="find"]');
            find.value = this._find || "";
        }
        lst.querySelector('[data-sc="opts"]').innerHTML = opts || '<p class="note">The view has no date or number column people can use.</p>';
        lst.querySelector('[data-sc="most"]').hidden = !full;
        var no = lst.querySelector('[data-sc="not"]');
        no.textContent = not ? "Not offered: " + not + "." : ""; no.hidden = !not;
        this.filterList();
    }

    filterList() {
        var box = this.refs && this.refs.scols, q = String(this._find || "").trim().toLowerCase();
        if (!box) return;
        box.querySelectorAll('[data-sc="opts"] label').forEach(function (l) { l.hidden = !!q && l.dataset.find.indexOf(q) < 0; });
    }
}
Formio.use({ components: { epfDashSliderCols: epfDashSliderCols } });

// SliderStartsOn: which of the picked columns the slider shows when the form opens (none picked: the program's picks, the first one),
// with a line saying what the people using the form get.
class epfDashSliderStart extends FieldComponent {
    static schema(...extend) {
        return FieldComponent.schema({ type: "epfDashSliderStart", key: "sliderStartsOn", label: "SliderStartsOn", input: true }, ...extend);
    }
    get defaultSchema() { return epfDashSliderStart.schema(); }
    get emptyValue() { return ""; }

    render() {
        return super.render('<div class="epf-sstart"><select class="form-control" ref="sstart" aria-label="SliderStartsOn"></select><p class="epf-swhy" ref="swhy"></p></div>');
    }

    attach(element) {
        this.loadRefs(element, { sstart: "single", swhy: "single" });
        var r = super.attach(element), self = this;
        if (this.refs.sstart) this.addEventListener(this.refs.sstart, "change", function () { self.updateValue(self.refs.sstart.value, { modified: true }); self.draw(); });
        this.draw();
        return r;
    }

    getValue() { return this.dataValue; }
    setValue(value, flags) { var changed = super.setValue(value, flags); this.draw(); return changed; }
    keyOf() { var d = this.root ? this.root.data : this.data; return epfDashSliderKey(d).key + "|" + JSON.stringify(d.sliderColumns || []); }
    checkData(data, flags, row) {
        if (this.keyOf() !== this._key) this.draw();
        return super.checkData(data, flags, row);
    }

    draw() {
        var self = this, data = this.root ? this.root.data : this.data;
        if (!this.refs || !this.refs.sstart) return;
        this._key = this.keyOf();
        var my = this._seq = (this._seq || 0) + 1;
        epfDashSliderList(data).then(function (list) {
            var sel = self.refs && self.refs.sstart, why = self.refs && self.refs.swhy;
            if (my !== self._seq || !sel) return;
            var ok = !list.error, cols = Array.isArray(data.sliderColumns) ? data.sliderColumns : [];
            var picks = cols.length ? cols : ok ? (list.picks || []) : [];
            var name = function (c) { return ok ? epfDashSliderName(list, c) : c; };
            var cur = String(self.dataValue || "").toUpperCase(), hit = cols.filter(function (c) { return c.toUpperCase() === cur; })[0];
            var start = hit || picks[0] || "";
            sel.innerHTML = picks.length ? picks.map(function (c) { return '<option value="' + epfDashEsc(c) + '">' + epfDashEsc(name(c)) + '</option>'; }).join("") : '<option value=""></option>';
            sel.value = start;
            sel.disabled = !cols.length;
            why.textContent = !ok ? list.error
                : cols.length > 1 ? "The people using the form can switch the slider between these " + cols.length + " columns. It opens on " + name(start) + ", showing everything."
                : cols.length === 1 ? "The slider uses " + name(start) + ". It opens showing everything."
                : picks.length ? "Nothing picked, so the program picks: " + picks.map(name).join(", ") + " (dates and numbers that most records have)."
                : "Nothing picked, and the view has no date or number column that most records have: the form shows no slider.";
        });
    }
}
Formio.use({ components: { epfDashSliderStart: epfDashSliderStart } });

class epfWorkflowField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }

    }

    static customProps() {
        return {
            type: "epfWorkflowField",
            name: "",
            label: "Workflow",
            labelPosition: "Floating",
            visible: true,
            visibleFormula: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onBeforeSubmit: "",
            onAfterSubmit: "",
            onBeforeApprove: "",
            onAfterApprove: "",
            onBeforeReject: "",
            onAfterReject: "",
            onBeforeClarify: "",
            onAfterClarify: "",
            onBeforeClarifySelect: "",
            onAfterClarifySelect: "",
            onBeforeClarifyAll: "",
            onAfterClarifyAll: "",
            onBeforeWithdraw: "",
            onAfterWithdraw: "",
            onBeforeResubmit: "",
            onAfterResubmit: "",
            onCancel: "",
            onBeforeRedirect: "",
            onAfterRedirect: "",
            onInsertRoutingList: "",

            wfScrnType: "auto",
            wfRoutingListVisible: true,
            wfRoutingStatusVisible: true,
            wfRoutingListBrws: "",
            wfRoutingStatusBrws: "",

            // Applicant
            //// Submitting state
            wfApSmOptionalCCD: "",
            wfApSmOptionalCCV: "",

            wfApSmNoteToCCD: "",
            wfApSmNoteToCCV: "",

            wfApSmBtnSubmitD: "",
            wfApSmBtnSubmitV: "",

            //// Submitted state
            wfApSmtPrevCommentsD: "",
            wfApSmtPrevCommentsV: "",

            wfApSmtRemkD: "",
            wfApSmtRemkDV: "",

            wfApSmtRedirectToD: "",
            wfApSmtRedirectToV: "",

            wfApSmtOptionalCCD: "",
            wfApSmtOptionalCCV: "",

            wfApSmtNoteToCCD: "",
            wfApSmtNoteToCCV: "",

            wfApSmtBtnWithdrawD: "",
            wfApSmtBtnWithdrawV: "",

            wfApSmtBtnRedirectD: "",
            wfApSmtBtnRedirectV: "",

            //// Clarifying state
            wfApClPrevCommentsD: "",
            wfApClPrevCommentsV: "",

            wfApClRemkD: "",
            wfApClRemkDescV: "",

            wfApClRedirectToD: "",
            wfApClRedirectToV: "",

            wfApClOptionalCCD: "",
            wfApClOptionalCCV: "",

            wfApClNoteToCCD: "",
            wfApClNoteToCCV: "",

            wfApClBtnWithdrawD: "",
            wfApClBtnWithdrawV: "",

            wfApClBtnRedirectD: "",
            wfApClBtnRedirectV: "",

            wfApClBtnResubmitD: "",
            wfApClBtnResubmitV: "",

            wfApApvBtnCancelV: "hidden",

            // Approver
            //// Approval state
            wfAvApvPrevCommentsD: "",
            wfAvApvPrevCommentsV: "",

            wfAvApvRemkD: "",
            wfAvApvRemkDescV: "",

            wfAvApvRedirectToD: "",
            wfAvApvRedirectToV: "",

            wfAvApvOptionalCCD: "",
            wfAvApvOptionalCCV: "",

            wfAvApvNoteToCCD: "",
            wfAvApvNoteToCCV: "",

            wfAvApvClarifySelectD: "",
            wfAvApvClarifySelectV: "",

            wfAvApvBtnRedirectD: "",
            wfAvApvBtnRedirectV: "",

            wfAvApvBtnClarifyD: "",
            wfAvApvBtnClarifyV: "",

            wfAvApvBtnClarifySelectD: "",
            wfAvApvBtnClarifySelectV: "",

            wfAvApvBtnClarifyAllD: "",
            wfAvApvBtnClarifyAllV: "",

            wfAvApvBtnApproveD: "",
            wfAvApvBtnApproveV: "",

            wfAvApvBtnRejectD: "",
            wfAvApvBtnRejectV: "",

            wfAvApvBtnAddRecipientD: "",
            wfAvApvBtnAddRecipientV: "",

            //// Clarifying
            wfAvClPrevCommentsD: "",
            wfAvClPrevCommentsV: "",

            wfAvClRemkD: "",
            wfAvClRemkDescV: "",

            wfAvClRedirectToD: "",
            wfAvClRedirectToV: "",

            wfAvClOptionalCCD: "",
            wfAvClOptionalCCV: "",

            wfAvClNoteToCCD: "",
            wfAvClNoteToCCV: "",

            wfAvClClarifySelectD: "",
            wfAvClClarifySelectV: "",

            wfAvClBtnRedirectD: "",
            wfAvClBtnRedirectV: "",

            wfAvClBtnClarifyD: "",
            wfAvClBtnClarifyV: "",

            wfAvClBtnClarifySelectD: "",
            wfAvClBtnClarifySelectV: "",

            wfAvClBtnClarifyAllD: "",
            wfAvClBtnClarifyAllV: "",

            wfAvClBtnApproveD: "",
            wfAvClBtnApproveV: "",

            wfAvClBtnRejectD: "",
            wfAvClBtnRejectV: "",

            wfAvClBtnAddRecipientD: "",
            wfAvClBtnAddRecipientV: "",

            wfCustCodePending: "",
            wfCustCodeApproved: "",
            wfCustCodeRejected: "",
            wfCustCodeClarified: "",
            wfCustCodeWithdrawn: "",
            wfStatusUpdate: "",
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "wfRoutingListVisible",
                            label: "RoutingListVisible",
                            tooltip: get_tooltip("wfRoutingListVisible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "wfRoutingStatusVisible",
                            label: "RoutingStatusVisible",
                            tooltip: get_tooltip("wfRoutingStatusVisible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfRoutingListBrws",
                            label: "RoutingListBrwsID",
                            tooltip: get_tooltip("wfRoutingListBrws"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfRoutingStatusBrws",
                            label: "RoutingStatusBrwsID",
                            tooltip: get_tooltip("wfRoutingStatusBrws"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "wfScrnType",
                            label: "ScreenType",
                            tooltip: get_tooltip("wfScrnType"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Auto",
                                        value: "auto",
                                    },
                                    {
                                        label: "Applicant",
                                        value: "applicantScrn",
                                    },
                                    {
                                        label: "Approver",
                                        value: "approvalScrn",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'circulateStatus',
                    legend: 'Circulation Status',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "wfStatusUpdate",
                            label: "Status Auto Update",
                            tooltip: get_tooltip("wfStatusUpdate"),
                            labelPosition: "left-right",
                            widget: "html5",
                            placeholder: "(Default)",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfCustCodePending",
                            label: "Pending Code",
                            tooltip: get_tooltip("wfCustCodePending"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfCustCodeApproved",
                            label: "Approved Code",
                            tooltip: get_tooltip("wfCustCodeApproved"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfCustCodeRejected",
                            label: "Rejected Code",
                            tooltip: get_tooltip("wfCustCodeRejected"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfCustCodeClarified",
                            label: "Clarified Code",
                            tooltip: get_tooltip("wfCustCodeClarified"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "wfCustCodeWithdrawn",
                            label: "Withdrawn Code",
                            tooltip: get_tooltip("wfCustCodeWithdrawn"),
                            labelPosition: "left-right",
                            placeholder: "(Default)"
                        }
                    ]
                }]
            }, {
                key: "aplnTab",
                label: "Applicant Settings",
                weight: 1,
                components: [{
                    type: "tabs",
                    key: "aplnTabs",
                    components: [{
                        key: "aplnBeforeSubmitTab",
                        label: "Before Submit",
                        weight: 0,
                        components: [{
                            type: 'fieldset',
                            key: 'wfApSmLabel',
                            legend: 'Override Labels',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmOptionalCCD",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfApSmOptionalCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmNoteToCCD",
                                label: "Note To CC Officer Field",
                                tooltip: get_tooltip("wfApSmNoteToCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmBtnSubmitD",
                                label: "Submit Button",
                                tooltip: get_tooltip("wfApSmBtnSubmitD"),
                                labelPosition: "left-right"
                            }]
                        }, {
                            type: 'fieldset',
                            key: 'wfApSmVisible',
                            legend: 'Override Visibility',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmOptionalCCV",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfApSmOptionalCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmNoteToCCV",
                                label: "Note To CC Officer Field",
                                tooltip: get_tooltip("wfApSmNoteToCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmBtnSubmitV",
                                label: "Submit Button",
                                tooltip: get_tooltip("wfApSmBtnSubmitV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }]
                        }]
                    }, {
                        key: "aplnSubmittedTab",
                        label: "After Submit",
                        weight: 1,
                        components: [{
                            type: 'fieldset',
                            key: 'wfApSmtLabel',
                            legend: 'Override Labels',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtPrevCommentsD",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfApSmtPrevCommentsD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtRemkD",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfApSmtRemkD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtRedirectToD",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfApSmtRedirectToD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtOptionalCCD",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfApSmtOptionalCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtNoteToCCD",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfApSmtNoteToCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtBtnWithdrawD",
                                label: "Withdraw Button",
                                tooltip: get_tooltip("wfApSmtBtnWithdrawD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApSmtBtnRedirectD",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfApSmtBtnRedirectD"),
                                labelPosition: "left-right"
                            }]
                        }, {
                            type: 'fieldset',
                            key: 'wfApSmtVisible',
                            legend: 'Override Visibility',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtPrevCommentsV",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfApSmtPrevCommentsV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtRemkDescV",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfApSmtRemkDescV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtRedirectToV",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfApSmtRedirectToV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtOptionalCCV",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfApSmtOptionalCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtNoteToCCV",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfApSmtNoteToCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtBtnWithdrawV",
                                label: "Withdraw Button",
                                tooltip: get_tooltip("wfApSmtBtnWithdrawV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApSmtBtnRedirectV",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfApSmtBtnRedirectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }]
                        }]
                    }, {
                        key: "aplnClarifyTab",
                        label: "Clarification",
                        weight: 2,
                        components: [{
                            type: 'fieldset',
                            key: 'wfAplnClarifyLabel',
                            legend: 'Override Labels',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClPrevCommentsD",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfApClPrevCommentsD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClRemkD",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfApClRemkD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClRedirectToD",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfApClRedirectToD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClOptionalCCD",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfApClOptionalCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClNoteToCCD",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfApClNoteToCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClBtnWithdrawD",
                                label: "Withdraw Button",
                                tooltip: get_tooltip("wfApClBtnWithdrawD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClBtnRedirectD",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfApClBtnRedirectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfApClBtnResubmitD",
                                label: "Resubmit Button",
                                tooltip: get_tooltip("wfApClBtnResubmitD"),
                                labelPosition: "left-right"
                            }]
                        }, {
                            type: 'fieldset',
                            key: 'wfAplnClarifyVisible',
                            legend: 'Override Visibility',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClPrevCommentsV",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfApClPrevCommentsV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClRemkDescV",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfApClRemkDescV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClRedirectToV",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfApClRedirectToV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClOptionalCCV",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfApClOptionalCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClNoteToCCV",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfApClNoteToCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClBtnWithdrawV",
                                label: "Withdraw Button",
                                tooltip: get_tooltip("wfApClBtnWithdrawV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClBtnRedirectV",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfApClBtnRedirectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApClBtnResubmitV",
                                label: "Resubmit Button",
                                tooltip: get_tooltip("wfApClBtnResubmitV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }]
                        }]
                    }, {
                        key: "aplnApprovedTab",
                        label: "After Approved",
                        weight: 2,
                        components: [{
                            type: 'fieldset',
                            key: 'wfAplnApprovedVisible',
                            legend: 'Override Visibility',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfApApvBtnCancelV",
                                label: "Cancel Button",
                                tooltip: get_tooltip("wfApApvBtnCancelV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }]
                        }]
                    }
                    ]
                }]
            }, {
                key: "aprvTab",
                label: "Approver Settings",
                weight: 2,
                components: [{
                    type: "tabs",
                    key: "aprvTabs",
                    components: [{
                        key: "aprvApprovalTab",
                        label: "Approval",
                        weight: 0,
                        components: [{
                            type: 'fieldset',
                            key: 'wfAvApvLabel',
                            legend: 'Override Labels',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvPrevCommentsD",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfAvApvPrevCommentsD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvRemkD",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfAvApvRemkD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvRedirectToD",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfAvApvRedirectToD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvOptionalCCD",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfAvApvOptionalCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvNoteToCCD",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfAvApvNoteToCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvClarifySelectD",
                                label: "Clarify Select Field",
                                tooltip: get_tooltip("wfAvApvClarifySelectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnRedirectD",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfAvApvBtnRedirectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnClarifyD",
                                label: "Clarify Button",
                                tooltip: get_tooltip("wfAvApvBtnClarifyD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnClarifySelectD",
                                label: "Clarify (Select) Button",
                                tooltip: get_tooltip("wfAvApvBtnClarifySelectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnClarifyAllD",
                                label: "Clarify (All) Button",
                                tooltip: get_tooltip("wfAvApvBtnClarifyAllD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnApproveD",
                                label: "Approve Button",
                                tooltip: get_tooltip("wfAvApvBtnApproveD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnRejectD",
                                label: "Reject Button",
                                tooltip: get_tooltip("wfAvApvBtnRejectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvApvBtnAddRecipientD",
                                label: "Add Recipient Button",
                                tooltip: get_tooltip("wfAvApvBtnAddRecipientD"),
                                labelPosition: "left-right"
                            }]
                        }, {
                            type: 'fieldset',
                            key: 'wfAvApvVisible',
                            legend: 'Override Visibility',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvPrevCommentsV",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfAvApvPrevCommentsV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvRemkDescV",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfAvApvRemkDescV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvRedirectToV",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfAvApvRedirectToV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvOptionalCCV",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfAvApvOptionalCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvNoteToCCV",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfAvApvNoteToCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvClarifySelectV",
                                label: "Clarify Select Field",
                                tooltip: get_tooltip("wfAvApvClarifySelectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnRedirectV",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfAvApvBtnRedirectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnClarifyV",
                                label: "Clarify Button",
                                tooltip: get_tooltip("wfAvApvBtnClarifyV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnClarifySelectV",
                                label: "Clarify (Select) Button",
                                tooltip: get_tooltip("wfAvApvBtnClarifySelectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnClarifyAllV",
                                label: "Clarify (All) Button",
                                tooltip: get_tooltip("wfAvApvBtnClarifyAllV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnApproveV",
                                label: "Approve Button",
                                tooltip: get_tooltip("wfAvApvBtnApproveV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnRejectV",
                                label: "Reject Button",
                                tooltip: get_tooltip("wfAvApvBtnRejectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvApvBtnAddRecipientV",
                                label: "Add Recipient Button",
                                tooltip: get_tooltip("wfAvApvBtnAddRecipientV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }]
                        }]
                    }, {
                        key: "aprvClarifyTab",
                        label: "Clarification",
                        weight: 1,
                        components: [{
                            type: 'fieldset',
                            key: 'wfAprvClarifyLabel',
                            legend: 'Override Labels',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClPrevCommentsD",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfAvClPrevCommentsD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClRemkD",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfAvClRemkD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClRedirectToD",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfAvClRedirectToD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClOptionalCCD",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfAvClOptionalCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClNoteToCCD",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfAvClNoteToCCD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClClarifySelectD",
                                label: "Clarify Select Field",
                                tooltip: get_tooltip("wfAvClClarifySelectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnRedirectD",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfAvClBtnRedirectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnClarifyD",
                                label: "Clarify Button",
                                tooltip: get_tooltip("wfAvClBtnClarifyD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnClarifySelectD",
                                label: "Clarify (Select) Button",
                                tooltip: get_tooltip("wfAvClBtnClarifySelectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnClarifyAllD",
                                label: "Clarify (All) Button",
                                tooltip: get_tooltip("wfAvClBtnClarifyAllD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnApproveD",
                                label: "Approve Button",
                                tooltip: get_tooltip("wfAvClBtnApproveD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnRejectD",
                                label: "Reject Button",
                                tooltip: get_tooltip("wfAvClBtnRejectD"),
                                labelPosition: "left-right"
                            }, {
                                input: true,
                                tableView: true,
                                type: "textfield",
                                key: "wfAvClBtnAddRecipientD",
                                label: "Add Recipient Button",
                                tooltip: get_tooltip("wfAvClBtnAddRecipientD"),
                                labelPosition: "left-right"
                            }]
                        }, {
                            type: 'fieldset',
                            key: 'wfAprvClarifyVisible',
                            legend: 'Override Visibility',
                            components: [{
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClPrevCommentsV",
                                label: "Previous Comments Field",
                                tooltip: get_tooltip("wfAvClPrevCommentsV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClRemkDescV",
                                label: "Workflow Remark Field",
                                tooltip: get_tooltip("wfAvClRemkDescV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClRedirectToV",
                                label: "Redirect To Field",
                                tooltip: get_tooltip("wfAvClRedirectToV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClOptionalCCV",
                                label: "Optional CC To Field",
                                tooltip: get_tooltip("wfAvClOptionalCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClNoteToCCV",
                                label: "Note to CC Officer Field",
                                tooltip: get_tooltip("wfAvClNoteToCCV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClClarifySelectV",
                                label: "Clarify Select Field",
                                tooltip: get_tooltip("wfAvClClarifySelectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnRedirectV",
                                label: "Redirect Button",
                                tooltip: get_tooltip("wfAvClBtnRedirectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnClarifyV",
                                label: "Clarify Button",
                                tooltip: get_tooltip("wfAvClBtnClarifyV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnClarifySelectV",
                                label: "Clarify (Select) Button",
                                tooltip: get_tooltip("wfAvClBtnClarifySelectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnClarifyAllV",
                                label: "Clarify (All) Button",
                                tooltip: get_tooltip("wfAvClBtnClarifyAllV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnApproveV",
                                label: "Approve Button",
                                tooltip: get_tooltip("wfAvClBtnApproveV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnRejectV",
                                label: "Reject Button",
                                tooltip: get_tooltip("wfAvClBtnRejectV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }, {
                                input: true,
                                tableView: true,
                                type: "select",
                                key: "wfAvClBtnAddRecipientV",
                                label: "Add Recipient Button",
                                tooltip: get_tooltip("wfAvClBtnAddRecipientV"),
                                labelPosition: "left-right",
                                widget: "html5",
                                data: {
                                    values: [
                                        {
                                            label: "Auto",
                                            value: "auto",
                                        },
                                        {
                                            label: "Hidden",
                                            value: "hidden",
                                        }
                                    ]
                                }
                            }]
                        }]
                    }]
                }]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 3,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeSubmit",
                            label: "onBeforeSubmit",
                            tooltip: get_tooltip("onBeforeSubmit"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterSubmit",
                            label: "onAfterSubmit",
                            tooltip: get_tooltip("onAfterSubmit"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeApprove",
                            label: "onBeforeApprove",
                            tooltip: get_tooltip("onBeforeApprove"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterApprove",
                            label: "onAfterApprove",
                            tooltip: get_tooltip("onAfterApprove"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeReject",
                            label: "onBeforeReject",
                            tooltip: get_tooltip("onBeforeReject"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterReject",
                            label: "onAfterReject",
                            tooltip: get_tooltip("onAfterReject"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeClarify",
                            label: "onBeforeClarify",
                            tooltip: get_tooltip("onBeforeClarify"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterClarify",
                            label: "onAfterClarify",
                            tooltip: get_tooltip("onAfterClarify"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeClarifySelect",
                            label: "onBeforeClarifySelect",
                            tooltip: get_tooltip("onBeforeClarifySelect"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterClarifySelect",
                            label: "onAfterClarifySelect",
                            tooltip: get_tooltip("onAfterClarifySelect"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeClarifyAll",
                            label: "onBeforeClarifyAll",
                            tooltip: get_tooltip("onBeforeClarifyAll"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterClarifyAll",
                            label: "onAfterClarifyAll",
                            tooltip: get_tooltip("onAfterClarifyAll"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeWithdraw",
                            label: "onBeforeWithdraw",
                            tooltip: get_tooltip("onBeforeWithdraw"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterWithdraw",
                            label: "onAfterWithdraw",
                            tooltip: get_tooltip("onAfterWithdraw"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeResubmit",
                            label: "onBeforeResubmit",
                            tooltip: get_tooltip("onBeforeResubmit"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterResubmit",
                            label: "onAfterResubmit",
                            tooltip: get_tooltip("onAfterResubmit"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onCancel",
                            label: "onCancel",
                            tooltip: get_tooltip("onCancel"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBeforeRedirect",
                            label: "onBeforeRedirect",
                            tooltip: get_tooltip("onBeforeRedirect"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onAfterRedirect",
                            label: "onAfterRedirect",
                            tooltip: get_tooltip("onAfterRedirect"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onInsertRoutingList",
                            label: "onInsertRoutingList",
                            tooltip: get_tooltip("onInsertRoutingList"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }
            ]
        }];



        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Workflow',
            group: 'basic',
            icon: 'fa fa-sitemap',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfWorkflowField.schema()
        };
    }

    render(children) {

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("text-align", "center")
            .css("display", "flex")
            .css("flex-direction", "column")
            .css("height", 200);

        var input = $('<span>')
            .addClass("fa fa-sitemap")
            .css("margin", "auto")
            .css("display", "block")
            .css("color", "silver")
            .css("font-size", "80px");

        var note = $('<span>')
            .css("margin", "auto")
            .css("display", "block")
            .css("color", "red")
            .css("width", "100%")
            .css("word-break", "break-word")
            .text("Please note: the following fields must exists on the screen. " +
                "COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO,EMPE_ID,SUBMIT_ID,TRNS_DATE,CIRCULATE_STS,CIRCULATE_DATE,APP_ID,WF_ID,FORM_TEXT,REF_DOC_TYPE,REF_DEPT_CODE,REF_RUN_NO");

        container.append(input);
        container.append(note);
        wrapper.append(container);
        return super.render(wrapper.html());
    }

}

class epfStarRatingField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        DisableDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }

    }

    static customProps() {
        return {
            type: "epfStarRatingField",
            name: "",
            label: "StarRating",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            defValue: "",
            visible: true,
            visibleFormula: "",
            starCount: 5,
            minLabel: "minimum",
            maxLabel: "maximum",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            onChange: ""
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "defValue",
                            label: "DefValue",
                            tooltip: get_tooltip("defValue"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelAlign",
                            label: "LabelAlign",
                            tooltip: get_tooltip("labelAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "Left",
                                    },
                                    {
                                        label: "Center",
                                        value: "Center",
                                    },
                                    {
                                        label: "Right",
                                        value: "Right",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "labelWidth",
                            label: "LabelWidth",
                            tooltip: get_tooltip("labelWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "starCount",
                            label: "StarCount",
                            tooltip: get_tooltip("starCount"),
                            labelPosition: "left-right",
                            validate: {
                                min: 1,
                                max: 10
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "minLabel",
                            label: "MinLabel",
                            tooltip: get_tooltip("minLabel"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "maxLabel",
                            label: "MaxLabel",
                            tooltip: get_tooltip("maxLabel"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'validation',
                    legend: 'Validation',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "mandatoryCheck",
                            label: "MandatoryCheck",
                            tooltip: get_tooltip("mandatoryCheck"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "mandatoryFormula",
                            label: "MandatoryFormula",
                            tooltip: get_tooltip("mandatoryFormula"),
                            labelPosition: "left-right"
                        }
                    ]
                },
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'StarRating',
            group: 'basic',
            icon: 'fas fa-star-half-alt',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfStarRatingField.schema()
        };
    }

    render(children) {

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("display", "flex")
            .css("cursor", "pointer");

        var inputMinLabel = $('<span>')
            .css("margin-top", "auto")
            .css("margin-bottom", "auto")
            .css("padding", "0px 10px 0px 10px")
            .text(this.component.minLabel);
        container.append(inputMinLabel);

        var starCount = this.component.starCount;
        starCount = starCount > 10 ? 10 : starCount;
        for (let i = 1; i <= starCount; i++) {
            var input = $('<span>')
                .css("font-size", "30px")
                .css("color", "lightgray")
                .html("&#9733;");

            container.append(input);
        }

        var inputMaxLabel = $('<span>')
            .css("margin-top", "auto")
            .css("margin-bottom", "auto")
            .css("padding", "0px 10px 0px 10px")
            .text(this.component.maxLabel);
        container.append(inputMaxLabel);



        wrapper.append(container);
        return super.render(wrapper.html());
    }

}

class epfMemoField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }

    }

    static customProps() {
        return {
            type: "epfMemoField",
            name: "",
            label: "Memo Field",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            defValue: "",
            height: 300,
            visible: true,
            visibleFormula: "",
            fieldAttr: [
                "Add",
                "Update"
            ],
            enableFormula: "",
            showMenuBar: true,
            versionControl: false,
            versionCategoryField: "",
            boostrapControlWidth: "",
            boostrapCssClass: "",
            mandatoryCheck: false,
            mandatoryFormula: "",
            onChange: "",
            onBlur: "",
            onFocus: "",
            tabIndex: 0
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textarea",
                            key: "defValue",
                            label: "DefValue",
                            tooltip: get_tooltip("defValue"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "fieldAttr",
                            label: "EnableModes",
                            tooltip: get_tooltip("fieldAttr"),
                            labelPosition: "left-right",
                            widget: "choicesjs",
                            multiple: true,
                            data: {
                                values: [
                                    {
                                        label: "NeutralMode",
                                        value: "Neutral",
                                    },
                                    {
                                        label: "AddMode",
                                        value: "Add",
                                    },
                                    {
                                        label: "UpdateMode",
                                        value: "Update",
                                    },
                                    {
                                        label: "DeleteMode",
                                        value: "Delete",
                                    },
                                    {
                                        label: "EnquiryMode",
                                        value: "Enquiry",
                                    },
                                    {
                                        label: "PrintMode",
                                        value: "PrintMode",
                                    },
                                    {
                                        label: "QueryMode",
                                        value: "Query",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "enableFormula",
                            label: "EnableFormula",
                            tooltip: get_tooltip("enableFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelAlign",
                            label: "LabelAlign",
                            tooltip: get_tooltip("labelAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "Left",
                                    },
                                    {
                                        label: "Center",
                                        value: "Center",
                                    },
                                    {
                                        label: "Right",
                                        value: "Right",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "labelWidth",
                            label: "LabelWidth",
                            tooltip: get_tooltip("labelWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "height",
                            label: "Height",
                            tooltip: get_tooltip("height"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'behaviour',
                    legend: 'Behaviour',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "versionControl",
                            label: "Version Control",
                            tooltip: get_tooltip("versionControl"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "versionCategoryField",
                            label: "Version Category Field",
                            tooltip: get_tooltip("versionCategoryField"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "tabIndex",
                            label: "TabIndex",
                            tooltip: get_tooltip("tabIndex"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showMenuBar",
                            label: "ShowMenuBar",
                            tooltip: get_tooltip("showMenuBar"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'validation',
                    legend: 'Validation',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "mandatoryCheck",
                            label: "MandatoryCheck",
                            tooltip: get_tooltip("mandatoryCheck"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "mandatoryFormula",
                            label: "MandatoryFormula",
                            tooltip: get_tooltip("mandatoryFormula"),
                            labelPosition: "left-right"
                        }
                    ]
                }
                ]
            }, {
                key: "eventsTab",
                label: "Events",
                weight: 1,
                components: [{
                    type: 'fieldset',
                    key: 'events',
                    legend: 'Events',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onChange",
                            label: "OnChange",
                            tooltip: get_tooltip("onChange"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onBlur",
                            label: "OnBlur",
                            tooltip: get_tooltip("onBlur"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "onFocus",
                            label: "OnFocus",
                            tooltip: get_tooltip("onFocus"),
                            labelPosition: "left-right"
                        },
                    ]
                }
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'StarRating',
            group: 'basic',
            icon: 'fas fa-star-half-alt',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfMemoField.schema()
        };
    }

    render(children) {

        var height = this.component.height;
        if (height < 300) height = 300;

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("text-align", "center")
            .css("display", "flex")
            .css("height", height);

        var input = $('<span>')
            .addClass("fa fa-rectangle-list")
            .css("margin", "auto")
            .css("display", "block")
            .css("color", "silver")
            .css("font-size", "80px");

        container.append(input);
        wrapper.append(container);
        return super.render(wrapper.html());
    }

}

class epfSubFormField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        DisableDefValueAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }

    }

    static customProps() {
        return {
            type: "epfSubFormField",
            name: "",
            label: "SubForm",
            formId: "",
            screenKeys: "",
            targetKeys: "",
            scrnMode: "Add",
            boostrapCssClass: "",
            visible: true,
            visibleFormula: "",
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                "label": "Properties",
                "key": "properties",
                "weight": 0,
                "components": [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "formId",
                            label: "Form ID",
                            tooltip: get_tooltip("formId"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "screenKeys",
                            label: "ScreenKeys",
                            tooltip: get_tooltip("screenKeys"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "targetKeys",
                            label: "TargetKeys",
                            tooltip: get_tooltip("targetKeys"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "scrnMode",
                            label: "ScreenMode",
                            tooltip: get_tooltip("scrnMode"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Add",
                                        value: "Add",
                                    },
                                    {
                                        label: "Update",
                                        value: "Update",
                                    }
                                ]
                            }
                        },
                    ]
                },
                {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'FormField',
            group: 'basic',
            icon: 'fas fa-star-half-alt',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfWorkflowField.schema()
        };
    }

    render(children) {

        var height = this.component.height;
        if (height < 300) height = 300;

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("text-align", "center")
            .css("display", "flex")
            .css("height", height);

        var input = $('<span>')
            .addClass("fa fa-rectangle-list")
            .css("margin", "auto")
            .css("display", "block")
            .css("color", "silver")
            .css("font-size", "80px");

        container.append(input);
        wrapper.append(container);
        return super.render(wrapper.html());
    }
}

class epfProgressField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }

    }

    static customProps() {
        return {
            type: "epfProgressField",
            name: "",
            label: "Progress Bar",
            labelPosition: "Floating",
            labelAlign: "Left",
            labelWidth: "",
            defValue: 0,
            visible: true,
            visibleFormula: "",
            min: 0,
            max: 100,
            boostrapControlWidth: "",
            boostrapCssClass: "",
            fieldAttr: [
                "Add",
                "Update"
            ],
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "defValue",
                            label: "DefValue",
                            tooltip: get_tooltip("defValue"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "min",
                            label: "Minimum",
                            tooltip: get_tooltip("min"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "number",
                            key: "max",
                            label: "Maximum",
                            tooltip: get_tooltip("max"),
                            labelPosition: "left-right"
                        }
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelPosition",
                            label: "LabelPosition",
                            tooltip: get_tooltip("labelPosition"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "OnTop",
                                        value: "OnTop",
                                    },
                                    {
                                        label: "InLine",
                                        value: "InLine",
                                    },
                                    {
                                        label: "Floating",
                                        value: "Floating",
                                    },
                                    {
                                        label: "Hidden",
                                        value: "Hidden",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "labelAlign",
                            label: "LabelAlign",
                            tooltip: get_tooltip("labelAlign"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "Left",
                                        value: "Left",
                                    },
                                    {
                                        label: "Center",
                                        value: "Center",
                                    },
                                    {
                                        label: "Right",
                                        value: "Right",
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "labelWidth",
                            label: "LabelWidth",
                            tooltip: get_tooltip("labelWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapControlWidth",
                            label: "BoostrapControlWidth",
                            tooltip: get_tooltip("boostrapControlWidth"),
                            labelPosition: "left-right"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "visibleFormula",
                            label: "VisibleFormula",
                            tooltip: get_tooltip("visibleFormula"),
                            labelPosition: "left-right"
                        },
                    ]
                },
                ]
            }
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Progress Bar',
            group: 'basic',
            icon: 'fas fa-bars-progress',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfProgressField.schema()
        };
    }

    render(children) {

        var wrapper = $("<div></div>");
        var container = $("<div></div>")
            .css("display", "flex");

        container.dxProgressBar({
            min: this.component.min,
            max: this.component.max,
            value: parseInt(this.component.defValue),
            width: '100%',
            elementAttr: {
                'aria-label': 'Progress Bar',
            },
        });

        wrapper.append(container);
        return super.render(wrapper.html());
    }

}

class epfContainerField extends Container {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        AssignNewFieldName(this.component);
        AttachFieldIdAutoComplete();
        AttachCSSAutoComplete();
    }

    static customProps() {
        return {
            type: "epfContainerField",
            name: "",
            label: "Container",
            boostrapCssClass: "",
            visible: true,
            showLabel: false,
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    //static editForm = Formio.Components.components.textfield.editForm();
    static editForm = function () {

        editForm.components = [{
            type: "tabs",
            key: "tabs",
            components: [{
                label: "Properties",
                key: "properties",
                weight: 0,
                components: [{
                    type: 'fieldset',
                    key: 'data',
                    legend: 'Data',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "name",
                            label: "Name",
                            tooltip: get_tooltip("name"),
                            labelPosition: "left-right",
                            validate: {
                                custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                            }
                        },
                        {
                            type: "hidden",
                            customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "label",
                            label: "Label",
                            tooltip: get_tooltip("label"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'appearence',
                    legend: 'Appearence',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "textfield",
                            key: "boostrapCssClass",
                            label: "BoostrapCssClass",
                            tooltip: get_tooltip("boostrapCssClass"),
                            labelPosition: "left-right"
                        },
                    ]
                }, {
                    type: 'fieldset',
                    key: 'display',
                    legend: 'Display',
                    components: [
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "visible",
                            label: "Visible",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        },
                        {
                            input: true,
                            tableView: true,
                            type: "select",
                            key: "showLabel",
                            label: "Show Label",
                            tooltip: get_tooltip("visible"),
                            labelPosition: "left-right",
                            widget: "html5",
                            data: {
                                values: [
                                    {
                                        label: "True",
                                        value: true,
                                    },
                                    {
                                        label: "False",
                                        value: false,
                                    }
                                ]
                            }
                        }
                    ]
                },
                ]
            },
            ]
        }];

        return editForm;
    };

    /*
        Register this component to the Form Builder by providing the "builderInfo" object.
    */
    static builderInfo() {
        return {
            title: 'Container Field',
            group: 'basic',
            icon: 'fas fa-box',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfContainerField.schema()
        };
    }


    render(children) {
        return super.render();
    }
}

class epfItemListField extends FieldComponent {
    constructor(component, options, data) {
        super(component, options, data);
        this.checks = [];
        if (!this.component.name) {
            this.component.name = this.component.key;
        }
        AttachFieldIdAutoComplete();

        if (component.fieldAttr === null) {
            component.fieldAttr = [];
        }
    }

    static customProps() {
        return {
            type: "epfItemListField",
            name: "",
            visible: true,
            visibleFormula: "",
            brwsId: "",
            listType: "",
            screenId: "",
            screenKeys: "",
            targetKeys: "",
            titleCol: "",
            descCol: "",
            iconCol: "",
            pageSize: 10,
            onSelectionChanged: "",
            saveOnNavigate: true,
            addNewRecord: true,
        };
    }

    static schema() {
        return FieldComponent.schema(this.customProps());
    }

    static editForm = function () {
        editForm.components = [
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "name",
                tooltip: get_tooltip("name"),
                label: "Name",
                labelPosition: "left-right",
                validate: {
                    custom: 'var errMsg = checkFieldName(options.editComponent.name, input); valid = errMsg ? errMsg : true',
                }
            },
            {
                type: "hidden",
                customDefaultValue: "const { root } = instance;const comp = root.getComponent('name');if (comp) {comp.off('blur');comp.on('blur', () => {});data.init = true;}"
            },
            {
                input: true,
                tableView: true,
                type: "select",
                key: "visible",
                tooltip: get_tooltip("visible"),
                label: "Visible",
                labelPosition: "left-right",
                widget: "html5",
                data: {
                    values: [
                        { label: "True", value: true },
                        { label: "False", value: false }
                    ]
                }
            },
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "visibleFormula",
                label: "VisibleFormula",
                tooltip: get_tooltip("visibleFormula"),
                labelPosition: "left-right"
            },
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "brwsId",
                tooltip: get_tooltip("brwsId"),
                label: "BrwsId",
                labelPosition: "left-right"
            },
            {
                input: true,
                tableView: true,
                type: "select",
                key: "listType",
                tooltip: get_tooltip("listType"),
                label: "ListType",
                tooltip: get_tooltip("gridType"),
                labelPosition: "left-right",
                widget: "html5",
                data: {
                    values: [
                        {
                            label: "Brws",
                            value: "Brws",
                        },
                        {
                            label: "Navigate",
                            value: "Navigate",
                        }
                    ]
                }
            },
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "screenId",
                label: "NavigateScrnId",
                tooltip: get_tooltip("screenId"),
                labelPosition: "left-right"
            },
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "screenKeys",
                label: "ScreenKeys",
                tooltip: get_tooltip("screenKeys"),
                labelPosition: "left-right"
            },
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "targetKeys",
                label: "TargetKeys",
                tooltip: get_tooltip("targetKeys"),
                labelPosition: "left-right"
            },
            {
                type: 'fieldset',
                legend: 'Column Mapping',
                collapsible: true,
                components: [
                    {
                        input: true,
                        tableView: true,
                        type: "textfield",
                        key: "titleCol",
                        label: "Title Column",
                        placeholder: "e.g., EMP_NAME",
                        tooltip: get_tooltip("titleColumn"),
                        labelPosition: "left-right"
                    },
                    {
                        input: true,
                        tableView: true,
                        type: "textfield",
                        key: "descCol",
                        label: "Description Column",
                        placeholder: "e.g., DEPT_NAME",
                        tooltip: get_tooltip("descColumn"),
                        labelPosition: "left-right"
                    },
                    {
                        input: true,
                        tableView: true,
                        type: "textfield",
                        key: "iconCol",
                        label: "Icon Column",
                        placeholder: "e.g., EMP_PHOTO",
                        tooltip: get_tooltip("iconColumn"),
                        labelPosition: "left-right"
                    }
                ]
            },
            {
                input: true,
                tableView: true,
                type: "number",
                key: "pageSize",
                label: "PageSize",
                tooltip: get_tooltip("pageSize"),
                labelPosition: "left-right"
            },
            {
                input: true,
                tableView: true,
                type: "select",
                key: "addNewRecord",
                label: "AddNewRecord",
                tooltip: get_tooltip("addNewRecord"),
                labelPosition: "left-right",
                widget: "html5",
                data: {
                    values: [
                        {
                            label: "True",
                            value: true,
                        },
                        {
                            label: "False",
                            value: false,
                        }
                    ]
                }
            },
            {
                input: true,
                tableView: true,
                type: "select",
                key: "saveOnNavigate",
                label: "SaveOnNavigate",
                tooltip: get_tooltip("saveOnNavigate"),
                labelPosition: "left-right",
                widget: "html5",
                data: {
                    values: [
                        {
                            label: "True",
                            value: true,
                        },
                        {
                            label: "False",
                            value: false,
                        }
                    ]
                }
            },
            {
                input: true,
                tableView: true,
                type: "textfield",
                key: "onSelectionChanged",
                label: "OnSelectionChanged",
                tooltip: get_tooltip("onSelectionChanged"),
                labelPosition: "left-right"
            }
        ];

        return editForm;
    };

    static builderInfo() {
        return {
            title: 'List View Field',
            group: 'basic',
            icon: 'fa fa-list',
            weight: 70,
            documentation: 'http://help.form.io/userguide/#table',
            schema: epfItemListView.schema()
        };
    }

    render(children) {
        var wrapper = $('<div>');
        var listElement = $('<ul class="list-group">');

        // 1. Get mapping keys (defaults if not set)
        var titleKey = this.component.titleColumn || 'TITLE';
        var descKey = this.component.descColumn || 'DESC';
        var iconKey = this.component.iconColumn || 'ICON';

        // 2. Prepare Data: If no real data values, create a dummy item 
        var displayItems = this.component.values;
        if (!displayItems || displayItems.length === 0) {
            displayItems = [
                {
                    [titleKey]: `{${titleKey}}`,
                    [descKey]: `{${descKey}}`,
                    [iconKey]: ''
                }
            ];
        }

        // 3. Render List
        if (displayItems && displayItems.length > 0) {
            displayItems.forEach(function (item) {
                var listItem = $('<li class="list-group-item">');
                var flexContainer = $('<div class="d-flex align-items-center">');

                // Handle Icon
                var iconSrc = item[iconKey];
                // If the icon source is missing in preview, show a generic placeholder icon
                var imageElement;
                if (iconSrc) {
                    imageElement = $('<img>').attr('src', iconSrc);
                } else {
                    // Placeholder using FontAwesome or generic block
                    imageElement = $('<i>').addClass('fa fa-image fa-2x text-muted');
                }

                imageElement.css({
                    'width': '40px',
                    'height': '40px',
                    'margin-right': '15px',
                    'object-fit': 'cover',
                    'display': 'flex',
                    'align-items': 'center',
                    'justify-content': 'center'
                });

                var textContainer = $('<div>');

                // Use the dynamic keys to fetch text
                var titleText = item[titleKey] || '';
                var descText = item[descKey] || '';

                var titleElement = $('<h5>').addClass('mb-0 font-weight-bold').text(titleText);
                var descriptionElement = $('<p>').addClass('mb-0 text-muted').text(descText);

                textContainer.append(titleElement);
                textContainer.append(descriptionElement);

                flexContainer.append(imageElement);
                flexContainer.append(textContainer);

                listItem.append(flexContainer);
                listElement.append(listItem);
            });
        } else {
            listElement.append('<li class="list-group-item text-muted">No items to display.</li>');
        }

        wrapper.append(listElement);

        var template = wrapper.html();
        return super.render(template);
    }
}

Formio.use({
    components: {
        epfHeader: epfHeader,
        epfTextField: epfTextField,
        epfNumberField: epfNumberField,
        epfDateField: epfDateField,
        epfSelectField: epfSelectField,
        epfCheckField: epfCheckField,
        epfRadioField: epfRadioField,
        epfColumnsField: epfColumnsField,
        epfLabelField: epfLabelField,
        epfLiteralField: epfLiteralField,
        epfButtonField: epfButtonField,
        epfTabsField: epfTabsField,
        epfGridField: epfGridField,
        epfImageField: epfImageField,
        epfChatBoxField: epfChatBoxField,
        epfDashboardField: epfDashboardField,
        epfWorkflowField: epfWorkflowField,
        epfStarRatingField: epfStarRatingField,
        epfMemoField: epfMemoField,
        epfSubFormField: epfSubFormField,
        epfProgressField: epfProgressField,
        epfContainerField: epfContainerField,
        epfItemListField: epfItemListField
    }
});

function GetEpfCustomComponents() {
    return {
        title: 'Fields',
        weight: 10,
        default: true,
        components: {
            epfHeader: {
                title: 'Header',
                key: 'epfHeader',
                icon: 'header',
                schema: epfHeader.customProps()
            },
            epfTextField: {
                title: 'Text Field',
                key: 'epfTextField',
                icon: 'terminal',
                schema: epfTextField.customProps()
            },
            epfNumberField: {
                title: 'Number Field',
                key: 'epfNumberField',
                icon: 'hashtag',
                schema: epfNumberField.customProps()
            },
            epfDateField: {
                title: 'Date Field',
                key: 'epfDateField',
                icon: 'calendar',
                schema: epfDateField.customProps()
            },
            epfSelectField: {
                title: 'Select Field',
                key: 'epfSelectField',
                icon: 'th-list',
                schema: epfSelectField.customProps()
            },
            epfCheckField: {
                title: 'Check Field',
                key: 'epfCheckField',
                icon: 'check-square',
                schema: epfCheckField.customProps()
            },
            epfRadioField: {
                title: 'Radio Field',
                key: 'epfRadioField',
                icon: 'check-square',
                schema: epfRadioField.customProps()
            },
            epfColumnsField: {
                title: 'Columns Field',
                key: 'epfColumnsField',
                icon: 'columns',
                schema: epfColumnsField.customProps()
            },
            epfLabelField: {
                title: 'Label Field',
                key: 'epfLabelField',
                icon: 'font',
                schema: epfLabelField.customProps()
            },
            epfLiteralField: {
                title: 'Literal Field',
                key: 'epfLiteralField',
                icon: 'code',
                schema: epfLiteralField.customProps()
            },
            epfButtonField: {
                title: 'Button Field',
                key: 'epfButtonField',
                icon: 'stop',
                schema: epfButtonField.customProps()
            },
            epfTabsField: {
                title: 'Tab Field',
                key: 'epfTabsField',
                icon: 'folder-o',
                schema: epfTabsField.customProps()
            },
            epfGridField: {
                title: 'Grid Field',
                key: 'epfGridField',
                icon: 'th',
                schema: epfGridField.customProps()
            },
            epfImageField: {
                title: 'Image Field',
                key: 'epfImageField',
                icon: 'image',
                schema: epfImageField.customProps()
            },
            epfChatBoxField: {
                title: 'ChatBox',
                key: 'epfChatBoxField',
                icon: 'comments',
                schema: epfChatBoxField.customProps()
            },
            epfDashboardField: {
                title: 'Dashboard',
                key: 'epfDashboardField',
                icon: 'pie-chart',
                schema: epfDashboardField.customProps()
            },
            epfWorkflowField: {
                title: 'Workflow',
                key: 'epfWorkflowField',
                icon: 'sitemap',
                schema: epfWorkflowField.customProps()
            },
            epfStarRatingField: {
                title: 'Star Rating',
                key: 'epfStarRatingField',
                icon: 'fas fa-star-half-alt',
                schema: epfStarRatingField.customProps()
            },
            epfMemoField: {
                title: 'Memo Field',
                key: 'epfMemoField',
                icon: 'rectangle-list',
                schema: epfMemoField.customProps()
            },
            epfSubFormField: {
                title: 'Sub Form',
                key: 'epfSubFormField',
                icon: 'rectangle-list',
                schema: epfSubFormField.customProps()
            },
            epfProgressField: {
                title: 'Progress Bar',
                key: 'epfProgressField',
                icon: 'fas fa-bars-progress',
                schema: epfProgressField.customProps()
            },
            epfContainerField: {
                title: 'Container',
                key: 'epfContainerField',
                icon: 'fas fa-box',
                schema: epfContainerField.customProps()
            },
            epfItemListField: {
                title: 'Item List',
                key: 'epfItemListField',
                icon: 'rectangle-list',
                schema: epfItemListField.customProps()
            }
        }
    };
}

function AssignNewFieldName(component) {
    if (component && !component.name) {
        component.name = component.key;
        // make sure the name does not duplicate
        const prefix = component.key.replace(/\d+/g, '');
        component.name = `${prefix}_${component.id}`;
        component.key = component.name;
    }
}

function AttachFieldIdAutoComplete() {
    var nameInput = $("[name='data[name]']");
    if (nameInput.length == 0 || nameInput.data("uiAutocomplete")) {
        return;
    }

    nameInput.autocomplete({
        minLength: 0,
        source: Formio.fieldIds,
        appendTo: $('.formio-dialog'),
        messages: {
            noResults: '',
            results: function () { }
        },
        select: function (event, ui) {
            var nameComponent = _formioBuilder.editForm.getComponent("name");
            nameComponent.setValue(ui.item.value);
        }
    }).focus(function () {
        $(this).autocomplete("search", "");
    }).click(function () {
        $(this).autocomplete("search", "");
    });
}

function AttachDefValueAutoComplete() {
    var availableDefValues = [
        ":COMP_CODE",
        ":EMPE_ID",
        ":USER_ID",
        ":LANG_ID",
        ":DATE",
        ":DAY",
        ":MONTH",
        ":YEAR",
        ":YEAR_START",
        ":YEAR_END",
        ":SCRN_ID",
        ":SCRN_MODE",
        ":GUID",
        '=DLOOKUP("<SQL>")',
        '=GETPARENTFIELDVALUE("<FIELD_ID>")'
    ];

    var nameInput = $("[name='data[defValue]']");
    if (nameInput.length == 0 || nameInput.data("uiAutocomplete")) {
        return;
    }

    nameInput.autocomplete({
        minLength: 0,
        source: availableDefValues,
        appendTo: $('.formio-dialog'),
        messages: {
            noResults: '',
            results: function () { }
        },
        select: function (event, ui) {
            var nameComponent = _formioBuilder.editForm.getComponent("defValue");
            nameComponent.setValue(ui.item.value);
        }
    }).focus(function () {
        $(this).autocomplete("search", "");
    }).click(function () {
        $(this).autocomplete("search", "");
    });
}

function AttachCSSAutoComplete() {


    var nameInput = $('[name="data[boostrapCssClass]"], [name="data[boostrapControlWidth]"], [name="data[labelWidth]"], [name="data[columnLayoutBoostrapCssClass]"], [name^="data[columnSetting]"][name$="[boostrapCssClass]"]');
    if (nameInput.length == 0 || nameInput.data("uiAutocomplete")) {
        return;
    }

    nameInput.autocomplete({
        minLength: 1,
        source: function (request, response) {
            const words = request.term.split(" ");
            const lastWord = words.length > 0 ? words[words.length - 1] : "";
            const searchTerm = lastWord;
            const escapedSearchTerm = $.ui.autocomplete.escapeRegex(searchTerm);

            // Create a regular expression for word-specific matching
            // \b   : Word boundary (matches beginning or end of a word)
            // `searchTerm` : The actual text typed by the user
            // i    : Case-insensitive flag
            const matcher = new RegExp("\\b" + escapedSearchTerm, "i");

            // Perform filtering asynchronously
            setTimeout(() => {
                const filteredResults = $.grep(_availableCssValues, function (item) {
                    return matcher.test(item);
                });
                response(filteredResults); // Call response with results
            }, 0); // Defer the filtering to the next event loop cycle

            //// Filter the availableItems array
            //const filteredResults = $.grep(_availableCssValues, function (item) {
            //    // Test if the current item matches the regex
            //    return matcher.test(item);
            //});

            //// Call the 'response' callback with the filtered results
            //// This displays the suggestions to the user
            //response(filteredResults);
        },
        appendTo: $('.formio-dialog'),
        messages: {
            noResults: '',
            results: function () { }
        },
        select: function (event, ui) {
            if ($(this).attr("name").startsWith("data[columnSetting]")) {
                let index = 0;
                const match = $(this).attr("name").match(/\[(\d+)\]\[boostrapCssClass\]/);
                if (match && match[1]) {
                    index = parseInt(match[1], 10)
                }
                else {
                    return;
                }

                let component = _formioBuilder.editForm.getComponent("columnSetting");
                let columnSetting = component.getValue();
                columnSetting[index].boostrapCssClass = AppendText(columnSetting[index].boostrapCssClass, ui.item.value)
                component.setValue(columnSetting, { modified: true });
            }
            else {
                let propName = "";
                const match = $(this).attr("name").match(/\[([^\]]+)\]$/); // Matches content inside the last pair of []
                if (match && match[1]) {
                    propName = match[1];
                }
                else {
                    return;
                }

                let component = _formioBuilder.editForm.getComponent(propName);
                const newValue = AppendText(component.data[propName], ui.item.value);
                component.setValue(newValue);
            }

            event.preventDefault();
        }
    }).focus(function () {
        $(this).autocomplete("search", "");
    }).click(function () {
        $(this).autocomplete("search", "");
    }).keyup(function (event) {
        if (event.key == " ") {
            $(this).autocomplete("search", "");
        }
    });
}

function AppendText(currentValue, valueToAppend) {
    if (currentValue.includes(" ")) {
        let splitValues = currentValue.split(" ");
        currentValue = "";
        $.each(splitValues, function (index, value) {
            if (index <= splitValues.length - 2) {
                currentValue = currentValue + (currentValue ? " " : "") + value;
            }
        });
    }
    else {
        currentValue = "";
    }
    return currentValue + (currentValue ? " " : "") + valueToAppend;
}

function DisableDefValueAutoComplete() {
    var nameInput = $("[name='data[defValue]']");
    if (nameInput.length == 0 || !nameInput.data("uiAutocomplete")) {
        return;
    }

    nameInput.autocomplete({
        disabled: true
    });
}

function checkFieldName(name, value) {
    if (name == value) {
        return "";
    }

    var resultArr = Formio.Utils.searchComponents(_formioBuilder.form.components, { "name": value });
    if (resultArr.length > 0) {
        return "Field Id already exist!";
    }
    else if (!value) {
        return "Field Id cannot be empty!";
    }

    return "";
}

var _formioBuilder;
let _availableCssValues = getAllDefinedClasses('bootstrap');
let _formSchema = {
    "components": []
};

async function render_formio_form(containerId, formData, fieldIds) {

    Formio.fieldIds = fieldIds.split(','); // save fieldIds to Formio object, later to use for autocomplete at formio.epf.components.js
    _formioBuilder = await Formio.builder(document.getElementById(containerId), JSON.parse(formData), {
        noDefaultSubmitButton: true,
        noAlerts: true,
        builder: {
            basic: false,
            advanced: false,
            layout: false,
            data: false,
            premium: false,
            custom: GetEpfCustomComponents()
        },
        editForm: {
            key: 'api',
            ignore: true
        }
    });
}

function get_formio_form_schema() {
    return _formioBuilder.schema;
}

function get_formio_form_instance() {
    return _formioBuilder;
}

function get_tooltip(key) {
    var tooltips = [
        {
            key: "wfStatusUpdate",
            description: "Update Circulation Status automatically."
        },
        {
            key: "wfCustCodeWithdrawn",
            description: "Custom Circulation Status for Withdrawn State."
        },
        {
            key: "wfCustCodeClarified",
            description: "Custom Circulation Status for Clarified State."
        },
        {
            key: "wfCustCodeRejected",
            description: "Custom Circulation Status for Rejected State."
        },
        {
            key: "wfCustCodeApproved",
            description: "Custom Circulation Status for Approved State."
        },
        {
            key: "wfCustCodePending",
            description: "Custom Circulation Status for Pending State."
        },
        {
            key: "wfRoutingListBrws",
            description: "Specify custom Brws ID for Routing List Grid."
        },
        {
            key: "wfRoutingStatusBrws",
            description: "Specify custom Brws ID for Routing Status Grid."
        },
        {
            key: "wfScrnType",
            description: "Specify to display as applicant/approver role."
        },
        {
            key: "wfRoutingStatusVisible",
            description: "Display routing status grid."
        },
        {
            key: "wfRoutingListVisible",
            description: "Display routing list grid."
        },
        {
            key: "enableZoom",
            description: "Allow to zoom the image."
        },
        {
            key: "onAddNew",
            description: "Specifies BO function to call when grid add new record."
        },
        {
            key: "useSQLiteCache",
            description: "Cache data at client using SQLite Hybrid Mode."
        },
        {
            key: "buttonLabelCancel",
            description: "Label for Cancel button in multi-pick popup."
        },
        {
            key: "buttonLabelOk",
            description: "Label for Ok button in multi-pick popup."
        },
        {
            key: "mandatoryFormula",
            description: "Mandatory check with the condition based on formula."
        },
        {
            key: "mpType",
            description: "OneStep - Multi-Pick displays data directly from the Multi-Pick setup which define as MP_ID={Multi-Pick-ID} in KeyValues.\n\nTwoStep - Multi-Pick displays records in a two-part process. First, it shows a list of Multi-Pick setup records based on their BrwsId. Next, it displays data for a second selection, based on the specific Multi-Pick setup record chosen in the first step"
        },
        {
            key: "tabAlignment",
            description: "Specifies tab label alignment (Normal, Justify or Fill)."
        },
        {
            key: "tabSetting",
            description: "Specifies label for each tab."
        },
        {
            key: "tabCtrlType",
            description: "Specifies appearence of tab control."
        },
        {
            key: "columnSetting",
            description: "Specifies Boostrap column and other css classes for each column."
        },
        {
            key: "showAsSlider",
            description: "Specifies to show as slider for numeric type."
        },
        {
            key: "radioFieldType",
            description: "Specifies to show options as radio or buttons"
        },
        {
            key: "showMenuBar",
            description: "Specifies if the menu bar of memo field is visible."
        },
        {
            key: "versionCategoryField",
            description: "Specifies field id to use as version name for history of changes. The memo field will generate a new history record when there is new value in versionCategoryField."
        },
        {
            key: "versionControl",
            description: "Specifies whether to save history of changes. Please note the memo field's value will become JSON string for storing history of changes."
        },
        {
            key: "maxLabel",
            description: "Specifies the label for maximum side."
        },
        {
            key: "minLabel",
            description: "Specifies the label for minimum side."
        },
        {
            key: "starCount",
            description: "Specifies the number of stars to be display."
        },
        {
            key: "onInsertRoutingList",
            description: "Specifies BO function to call when inserting routing list for the application."
        },
        {
            key: "onAfterRedirect",
            description: "Specifies BO function to call after redirecting with application."
        },
        {
            key: "onBeforeRedirect",
            description: "Specifies BO function to call before redirecting with application."
        },
        {
            key: "onCancel",
            description: "Specifies BO function to call when cancelling with application."
        },
        {
            key: "onAfterResubmit",
            description: "Specifies BO function to call after resubmitting with application."
        },
        {
            key: "onBeforeResubmit",
            description: "Specifies BO function to call before resubmitting with application."
        },
        {
            key: "onAfterWithdraw",
            description: "Specifies BO function to call after withdrawing with application."
        },
        {
            key: "onBeforeWithdraw",
            description: "Specifies BO function to call before withdrawing with application."
        },
        {
            key: "onAfterClarifyAll",
            description: "Specifies BO function to call after clarifying to all recipients."
        },
        {
            key: "onBeforeClarifyAll",
            description: "Specifies BO function to call before clarifying to all recipients."
        },
        {
            key: "onAfterClarifySelect",
            description: "Specifies BO function to call after clarifying to selected recipients."
        },
        {
            key: "onBeforeClarifySelect",
            description: "Specifies BO function to call before clarifying to selected recipients."
        },
        {
            key: "onAfterClarify",
            description: "Specifies BO function to call after clarifying the application."
        },
        {
            key: "onBeforeClarify",
            description: "Specifies BO function to call before clarifying the application."
        },
        {
            key: "onAfterReject",
            description: "Specifies BO function to call after rejecting the application."
        },
        {
            key: "onBeforeReject",
            description: "Specifies BO function to call before rejecting the application."
        },
        {
            key: "onAfterApprove",
            description: "Specifies BO function to call after approving the application."
        },
        {
            key: "onBeforeApprove",
            description: "Specifies BO function to call before approving the application."
        },
        {
            key: "onAfterSubmit",
            description: "Specifies BO function to call after submitting the application."
        },
        {
            key: "onBeforeSubmit",
            description: "Specifies BO function to call before submitting the application."
        },
        {
            key: "OnMessageChanged",
            description: "Specifies BO function to call when a message is changed. e.g. user clicked like/dislike button."
        },
        {
            key: "onSend",
            description: "Specifies BO function to call when the new message is sending."
        },
        {
            key: "uploadImage",
            description: "Specifies if allow to upload image by clicking the image control."
        },
        {
            key: "height",
            description: "Specifies height of the control."
        },
        {
            key: "url",
            description: "Get or set the image source url."
        },
        {
            key: "onSelectionChanged",
            description: "Specifies BO function to call when the selected row has changed."
        },
        {
            key: "onAfterRender",
            description: "Specifies BO function to call after the grid has been rendered on the screen."
        },
        {
            key: "onGridAction",
            description: "Specifies BO function to call when the grid is on action. i.e.. add, update and delete."
        },
        {
            key: "showCommandButtons",
            description: "Specifies if the add/edit/delete command buttons are visible if GridType is Editable."
        },
        {
            key: "showGroupPanel",
            description: "Specifies if the group panel is visible for grouping rows."
        },
        {
            key: "showFilterOperationChooser",
            description: "Specifies if operation chooser is visible in the grid filter row."
        },
        {
            key: "showFilterRow",
            description: "Specifies if the grid filter row is visible."
        },
        {
            key: "displayToolbar",
            description: "Specifies if the grid toolbar is visible."
        },
        {
            key: "pageSize",
            description: "Specifies the number of rows display per page."
        },
        {
            key: "exportToExcel",
            description: "Specifies if allow export data to excel from grid control."
        },
        {
            key: "addNewRecord",
            description: "Specifies if allow to add new record in grid control."
        },
        {
            key: "deleteRecord",
            description: "Specifies if allow to delete record in grid control."
        },
        {
            key: "editRowOnClick",
            description: "Specifies whether the editing start when the row is clicked if the GridType is Editable."
        },
        {
            key: "gridType",
            description: "Specifies grid type."
        },
        {
            key: "showAsGridInMobile",
            description: "Keep remain to show as grid in mobile view."
        },
        {
            key: "targetKeys",
            description: "Field Ids in the selected row whose values are to be passed to next screen."
        },
        {
            key: "screenKeys",
            description: "Field Ids in the source screen whose values are to be passed to target screen."
        },
        {
            key: "popupLinkScreen",
            description: "Specifies whether to popup screen when navigating if GridType is Navigate."
        },
        {
            key: "screenId",
            description: "Specifies screen id to navigate if GridType is Navigate."
        },
        {
            key: "tabPagesAsDropdown",
            description: "Specifies whether tab headers to display as dropdown."
        },
        {
            key: "activeTabPageId",
            description: "Specifies index of tab to be actived once the screen is loaded."
        },
        {
            key: "tabLabels",
            description: "Specifies the label of tab headers by seaprating semicolon ';'."
        },
        {
            key: "tabCount",
            description: "Specifies the number of tabs."
        },
        {
            key: "fileUploadReadOnly",
            description: "Specifies whether file upload dialog must be readonly if the ButtonType is Upload."
        },
        {
            key: "disableOnClickEvent",
            description: "Specifies if the button to be disabled while executing click event."
        },
        {
            key: "saveOnNavigate",
            description: "Specifies if the current to be saved before navigation to the next screen."
        },
        {
            key: "buttonType",
            description: "Specifies the type of button."
        },
        {
            key: "paramKeys",
            description: "Get the id of the fields on the screen whose values are to be passed when the multipick is launched."
        },
        {
            key: "keyValues",
            description: "key value pairs to be passed to multipick, <KEY=VALUE,KEY=VALUE>."
        },
        {
            key: "literalType",
            description: "Specifies whether to display caption (UserDef) or load file from UserFiles folder (ReadFile)."
        },
        {
            key: "fileName",
            description: "File name under UserFiles folder to load if LiteralType is ReadFile."
        },
        {
            key: "caption",
            description: "Text to display."
        },
        {
            key: "textAlign",
            description: "Alignment of the text."
        },
        {
            key: "columnLayoutBoostrapCssClass",
            description: "Get or set the additional css class for the field."
        },
        {
            key: "columnWidth",
            description: "Specifies boostrap class for width of each column by seaprating semicolon ';'."
        },
        {
            key: "columnCount",
            description: "Specifies number of columns."
        },
        {
            key: "inline",
            description: "Specifies whether control must be in a line arrangment."
        },
        {
            key: "captionAlign",
            description: "Specifies location of the caption, left-side or right-side."
        },
        {
            key: "onClick",
            description: "Specifies BO function to call when the control has been clicked."
        },
        {
            key: "onFocus",
            description: "Specifies BO function to call when the control get focus."
        },
        {
            key: "onBlur",
            description: "Specifies BO function to call when the control lost focus."
        },
        {
            key: "onChange",
            description: "Specifies BO function to call when the value has changed."
        },
        {
            key: "multiple",
            description: "Specifies to show select field as dropdown or list control."
        },
        {
            key: "selectionMode",
            description: "Specifies single or multiple item selection if ShowAsList is true."
        },
        {
            key: "searchEnabled",
            description: "Allow to search item from the item list."
        },
        {
            key: "showTextWithID",
            description: "Display not only label but also value of item."
        },
        {
            key: "acceptCustomVal",
            description: "Allow to key in text."
        },
        {
            key: "values",
            description: "Specifies items to display."
        },
        {
            key: "brwsValue",
            description: "Specifies the column name to get as value when item is seleted."
        },
        {
            key: "brwsValue",
            description: "Specifies the column name to get as value when item is seleted."
        },
        {
            key: "brwsDisplay",
            description: "Specifies the column name to display when loading data from browse."
        },
        {
            key: "brwsId",
            description: "Specifies the browse Id to load data from browse."
        },
        {
            key: "dateTimeType",
            description: "Get or set datetime type of the field."
        },
        {
            key: "maxDate",
            description: "Set maximum date to allow for entry."
        },
        {
            key: "minDate",
            description: "Set minimum date to allow for entry."
        },
        {
            key: "headerLabel",
            description: "Get or set the title text of the screen."
        },
        {
            key: "name",
            description: "Get or set the name of the control"
        },
        {
            key: "label",
            description: "Get or set the label of the control"
        },
        {
            key: "defValue",
            description: "Get or set the default value of the control. Default value also can be the session and environment variables."
        },
        {
            key: "textBoxType",
            description: "Get or Set the TextBox type."
        },
        {
            key: "serialNoKeyFields",
            description: "Key field names by separating comma. if TextBox type is SerialNo, system will auto generate and assign Serial No to this field using those key fields."
        },
        {
            key: "docTypeField",
            description: "Document Type field name to genertae Running No. if TextBox type is RunNo, system will auto generate and assign Running No to this field using Document Type field."
        },
        {
            key: "deptCodeField",
            description: "Department Code field name to genertae Running No. if TextBox type is DeptCode, system will auto generate and assign Running No to this field using Department Code field."
        },
        {
            key: "fieldAttr",
            description: "Select the screen modes to enable this field."
        },
        {
            key: "enableFormula",
            description: "Set excel formula using the screen fields to enable this field."
        },
        {
            key: "visibleFormula",
            description: "Set excel formula using the screen fields to show this field."
        },
        {
            key: "placeHolder",
            description: "Get or set the place holder for the field."
        },
        {
            key: "labelPosition",
            description: "Get or set the label postion for the field."
        },
        {
            key: "labelAlign",
            description: "Get or set the label alignment for the field."
        },
        {
            key: "labelWidth",
            description: "Get or set the label width of the field using boostrap class. E.g. col-md-6 col-sm-8 col-12.."
        },
        {
            key: "boostrapControlWidth",
            description: "Get or set the control width of the field using boostrap class. E.g. col-md-6 col-sm-8 col-12.."
        },
        {
            key: "boostrapCssClass",
            description: "Get or set the additional css class for the field."
        },
        {
            key: "showSpinButton",
            description: "Up/Down spin button for the numeric type TextBox."
        },
        {
            key: "showClearButton",
            description: "Display a button within control to clear text."
        },
        {
            key: "fieldMask",
            description: "Get or set field mask format for the textbox. E.g. for phone number (000) 000-0000"
        },
        {
            key: "fieldType",
            description: "Get or set data type of the field."
        },
        {
            key: "maxLength",
            description: "Get or set maximum character length of the field if the field type is Character."
        },
        {
            key: "min",
            description: "Get or set minimum number of the field if the field type is Numeric."
        },
        {
            key: "max",
            description: "Get or set maximum number of the field if the field type is Numeric."
        },
        {
            key: "tabIndex",
            description: "Specifies the number of the element when the Tab key is used for navigating."
        },
        {
            key: "sqlDesc",
            description: "Get or set SQL template to get description of the value if TextBox Type is CodeDesc."
        },
        {
            key: "characterCase",
            description: "Get or set character case for the field."
        },
        {
            key: "rows",
            description: "Get or set number of rows to display when screen loaded."
        },
        {
            key: "visible",
            description: "Get or set visibility of the field."
        },
        {
            key: "brwsAssigns",
            description: "Specifies column names by separating comma, to get selected row for assignment."
        },
        {
            key: "brwsID",
            description: "Specifies browse id to use for picklist."
        },
        {
            key: "brwsKeys",
            description: "Specifies field names those used in browse's SQL template by separating comma."
        },
        {
            key: "brwsTarget",
            description: "Specifies target field names by separating comma, to assign the values from selected row."
        },
        {
            key: "footerText",
            description: "Specifies footer text to show in picklist popup."
        },
        {
            key: "criteria",
            description: "Specifies additional criteria for picklist browse SQL."
        },
        {
            key: "hideTextBox",
            description: "Specifies to show or hide textbox area in the picklist."
        },
        {
            key: "pickOnly",
            description: "Specifies to allow only selection or allow to key in text in the picklist."
        },
        {
            key: "verifyValue",
            description: "Specifies to verify user key in value against browse data."
        },
        {
            key: "mandatoryCheck",
            description: "Specifies to check mandatory for this field when add or update record."
        },
        {
            key: "listType",
            description: "Specifies List type."
        },
        {
            key: "titleColumn",
            description: "The column name from the data source to use for the Title."
        },
        {
            key: "descColumn",
            description: "The column name from the data source to use for the Description."
        },
        {
            key: "iconColumn",
            description: "The column name containing the image URL."
        },
    ];

    var tooltip = tooltips.find(user => user.key === key);
    if (tooltip) {
        return tooltip.description;
    }

    return "";
}

function getAllDefinedClasses(filterFileName = '') {
    const classListSet = new Set();
    const lowerCaseFilter = filterFileName.toLowerCase(); // Convert filter to lowercase for case-insensitive comparison

    for (let i = 0; i < document.styleSheets.length; i++) {
        const sheet = document.styleSheets[i];

        // Check if the stylesheet's href contains the filterFileName
        // If filterFileName is empty, this condition is effectively skipped,
        // or you can explicitly check if filterFileName is not empty.
        // Also, convert sheet.href to lowercase for case-insensitive comparison.
        if (filterFileName && (!sheet.href || !sheet.href.toLowerCase().includes(lowerCaseFilter))) {
            continue; // Skip this stylesheet if it doesn't match the filter
        }

        try {
            if (sheet.cssRules) {
                for (let j = 0; j < sheet.cssRules.length; j++) {
                    const rule = sheet.cssRules[j];

                    if (rule instanceof CSSStyleRule) {
                        const selectorText = rule.selectorText;
                        const matches = selectorText.matchAll(/\.([a-zA-Z0-9_-]+)/g);

                        for (const match of matches) {
                            classListSet.add(match[1]);
                        }
                    }
                }
            }
        } catch (e) {
            console.warn(`Could not access stylesheet ${sheet.href || 'inline style'}: ${e.message}`);
        }
    }

    const sortedClasses = Array.from(classListSet).sort();
    return sortedClasses;
}


function getCachedAnncCategories() {
    if (!_formioBuilder.anncCategoriesPromise) {
        _formioBuilder.anncCategoriesPromise = _sessionInstance
            .invokeMethodAsync("GetJsonStringAsync", "EpfScreen/GetAnnouncementCategories")
            .then(function (retData) {
                var parsed = typeof retData === "string" ? JSON.parse(retData) : retData;
                var list = Array.isArray(parsed) ? parsed : (parsed.data || []);

                return list.map(function (item) {
                    var val = typeof item === "string" ? item : (item.ANNC_CATEGORY || "");
                    return { label: val, value: val };
                });
            })
            .catch(function (err) {
                // Reset on failure so the user can retry on next open
                _formioBuilder.anncCategoriesPromise = null;
                throw err;
            });
    }
    return _formioBuilder.anncCategoriesPromise;
}